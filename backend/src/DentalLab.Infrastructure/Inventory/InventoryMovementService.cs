using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Application.Inventory;
using DentalLab.Domain.Common;
using DentalLab.Domain.Inventory;
using DentalLab.Domain.Orders;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Orders;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Infrastructure.Inventory;

/// <summary>
/// The inventory ledger (T29, D017): idempotent recording of immutable StockIn, StockOut and Adjustment
/// movements, and stock derived from the ledger (per material and per batch). Stock is never stored and
/// never negative. There is no valuation, cost, automatic consumption or BOM.
/// </summary>
/// <remarks>
/// <para>Lock order: the material row (<c>FOR UPDATE</c>), then the batch row and the optional order row
/// (<c>FOR SHARE</c>). Every
/// movement of a material takes the same material lock, so concurrent movements of one material are
/// serialized and each one reads the balances the previous ones committed. Material configuration changes
/// (<see cref="MaterialService.UpdateAsync"/>) take the same material lock, so batch tracking, the unit and
/// the unit's decimals can't change between a movement's checks and its commit.</para>
/// <para>Database guarantees independent of the service (triggers): rows are never updated, deleted or
/// truncated; an insert locks the material row and refuses a batch reference that doesn't match the
/// material's batch tracking, a quantity with more decimals than the unit allows, and any movement that
/// leaves the material or the batch with negative stock; a material change that contradicts recorded
/// movements is refused.</para>
/// </remarks>
public sealed class InventoryMovementService(DentalLabDbContext db, AuditLog audit, TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions FingerprintJson = new(JsonSerializerDefaults.Web);

    // ---- Reading ----------------------------------------------------------------------------------

    /// <summary>Movements, newest first, filtered server-side and paged.</summary>
    public async Task<PagedResult<MovementResponse>> ListAsync(PageRequest paging, MovementListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<InventoryMovement>().AsNoTracking();
        if (filter.MaterialId is { } materialId)
        {
            query = query.Where(movement => movement.MaterialId == materialId);
        }

        if (filter.BatchId is { } batchId)
        {
            query = query.Where(movement => movement.BatchId == batchId);
        }

        if (filter.Type is { } type)
        {
            query = query.Where(movement => movement.Type == type);
        }

        if (filter.OrderId is { } orderId)
        {
            query = query.Where(movement => movement.OrderId == orderId);
        }

        if (filter.DateFrom is { } from)
        {
            query = query.Where(movement => movement.MovementDate >= from);
        }

        if (filter.DateTo is { } to)
        {
            query = query.Where(movement => movement.MovementDate <= to);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await Project(query
                .OrderByDescending(movement => movement.CreatedAt)
                .ThenByDescending(movement => movement.Id)
                .Skip(paging.Skip)
                .Take(paging.PageSize))
            .ToListAsync(cancellationToken);

        return new PagedResult<MovementResponse>([.. rows.Select(ToResponse)], paging.Page, paging.PageSize, total);
    }

    public async Task<AdministrationResult<MovementResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await Project(db.Set<InventoryMovement>().AsNoTracking().Where(movement => movement.Id == id)).SingleOrDefaultAsync(cancellationToken);
        return row is null ? AdministrationResult.NotFound<MovementResponse>() : AdministrationResult.Ok(ToResponse(row));
    }

    /// <summary>Materials with their ledger stock, by name, filtered server-side (including below-minimum) and paged.</summary>
    public async Task<PagedResult<StockResponse>> ListStockAsync(PageRequest paging, StockListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var materials = db.Set<Material>().AsNoTracking();
        if (filter.IsActive is { } isActive)
        {
            materials = materials.Where(material => material.IsActive == isActive);
        }

        if (filter.CategoryId is { } categoryId)
        {
            materials = materials.Where(material => material.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + InventoryPersistence.EscapeLike(filter.Search.Trim()) + "%";
            materials = materials.Where(material => EF.Functions.ILike(material.Code, pattern, @"\") || EF.Functions.ILike(material.Name, pattern, @"\"));
        }

        var query = materials.Select(material => new StockRow
        {
            Id = material.Id,
            Code = material.Code,
            Name = material.Name,
            Unit = material.Unit,
            QuantityDecimals = material.QuantityDecimals,
            TracksBatches = material.TracksBatches,
            IsActive = material.IsActive,
            MinimumQuantity = material.MinimumQuantity,
            Quantity = db.Set<InventoryMovement>().Where(movement => movement.MaterialId == material.Id).Sum(movement => (decimal?)movement.Quantity) ?? 0m,
        });

        if (filter.BelowMinimum is { } below)
        {
            query = below
                ? query.Where(row => row.MinimumQuantity != null && row.Quantity < row.MinimumQuantity)
                : query.Where(row => row.MinimumQuantity == null || row.Quantity >= row.MinimumQuantity);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(row => row.Name)
            .ThenBy(row => row.Code)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<StockResponse>([.. rows.Select(ToStock)], paging.Page, paging.PageSize, total);
    }

    /// <summary>One material's ledger stock and every batch's stock (ordered by expiry, none last, then lot).</summary>
    public async Task<AdministrationResult<MaterialStockResponse>> GetStockAsync(Guid materialId, CancellationToken cancellationToken)
    {
        var material = await db.Set<Material>().AsNoTracking()
            .Where(row => row.Id == materialId)
            .Select(row => new StockRow
            {
                Id = row.Id,
                Code = row.Code,
                Name = row.Name,
                Unit = row.Unit,
                QuantityDecimals = row.QuantityDecimals,
                TracksBatches = row.TracksBatches,
                IsActive = row.IsActive,
                MinimumQuantity = row.MinimumQuantity,
                Quantity = db.Set<InventoryMovement>().Where(movement => movement.MaterialId == row.Id).Sum(movement => (decimal?)movement.Quantity) ?? 0m,
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (material is null)
        {
            return AdministrationResult.NotFound<MaterialStockResponse>();
        }

        var batches = await db.Set<MaterialBatch>().AsNoTracking()
            .Where(batch => batch.MaterialId == materialId)
            .OrderBy(batch => batch.ExpiryDate == null)
            .ThenBy(batch => batch.ExpiryDate)
            .ThenBy(batch => batch.LotNumber)
            .Select(batch => new
            {
                batch.Id,
                batch.LotNumber,
                batch.ExpiryDate,
                batch.IsActive,
                Quantity = db.Set<InventoryMovement>().Where(movement => movement.BatchId == batch.Id).Sum(movement => (decimal?)movement.Quantity) ?? 0m,
            })
            .ToListAsync(cancellationToken);

        return AdministrationResult.Ok(new MaterialStockResponse(
            ToStock(material),
            [.. batches.Select(batch => new BatchStockResponse(batch.Id, batch.LotNumber, batch.ExpiryDate, batch.IsActive, MaterialQuantities.AtScale(batch.Quantity, material.QuantityDecimals)))]));
    }

    // ---- Recording --------------------------------------------------------------------------------

    /// <summary>
    /// Records one movement atomically, idempotently for <paramref name="idempotencyKey"/>. In one transaction:
    /// the material row is locked; the quantity's decimals, the batch (required exactly for batch-tracked
    /// materials, belonging to the material, read <c>FOR SHARE</c>), the activity of material and batch and the
    /// optional order are checked; the material's and the batch's balances are read under the lock and must
    /// stay non-negative; then the movement and its audit entry are written. A failure leaves nothing behind
    /// and doesn't consume the key.
    /// </summary>
    /// <returns>
    /// The movement (also for a retry of the same request by the same user); 400 (validation, unknown material,
    /// batch or order, a future date, the unit's decimals); 409 <c>idempotency_key_reused</c>,
    /// <c>insufficient_stock</c>, <c>insufficient_batch_stock</c>, <c>material_inactive</c>, <c>batch_inactive</c>,
    /// <c>movement_order_cancelled</c>.
    /// </returns>
    public async Task<AdministrationResult<MovementResponse>> RecordAsync(Guid idempotencyKey, RecordMovementRequest request, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var fingerprint = Fingerprint(request);
        if (await ReplayAsync(idempotencyKey, fingerprint, userId, cancellationToken) is { } replay)
        {
            return replay;
        }

        var today = BusinessCalendar.Today(timeProvider);
        var movementDate = request.MovementDate ?? today;
        if (movementDate > today)
        {
            return AdministrationResult.Invalid<MovementResponse>("movementDate", "The movement date can't be in the future.");
        }

        var quantity = StockRules.LedgerQuantity(request.Type, request.Quantity);
        Guid movementId;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var materials = await db.Database.SqlQuery<LockedMaterialRow>(
                $"""SELECT "Code", "TracksBatches", "QuantityDecimals", "IsActive" FROM inventory.materials WHERE "Id" = {request.MaterialId} FOR UPDATE""")
                .ToListAsync(cancellationToken);
            if (materials.Count == 0)
            {
                return AdministrationResult.Invalid<MovementResponse>("materialId", "The material does not exist.");
            }

            // A concurrent request with this key may have committed while this one waited for the material.
            if (await db.Set<InventoryMovement>().AnyAsync(movement => movement.IdempotencyKey == idempotencyKey, cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return await ReplayAsync(idempotencyKey, fingerprint, userId, cancellationToken)
                    ?? throw new InvalidOperationException("The idempotency key exists, but no movement with it was found.");
            }

            var material = materials[0];
            if (!MaterialQuantities.IsValid(Math.Abs(quantity), material.QuantityDecimals))
            {
                return AdministrationResult.Invalid<MovementResponse>(
                    "quantity", string.Create(CultureInfo.InvariantCulture, $"The material's unit allows at most {material.QuantityDecimals} decimals."));
            }

            if (!material.IsActive && !StockRules.AllowedWhenInactive(quantity))
            {
                return AdministrationResult.Conflict<MovementResponse>(InventoryMovementErrorCodes.MaterialInactive);
            }

            LockedBatchRow? batch = null;
            if (material.TracksBatches)
            {
                if (request.BatchId is null)
                {
                    return AdministrationResult.Invalid<MovementResponse>("batchId", "The material tracks batches: a batch is required.");
                }

                var batches = await db.Database.SqlQuery<LockedBatchRow>(
                    $"""SELECT "LotNumber", "IsActive" FROM inventory.material_batches WHERE "Id" = {request.BatchId} AND "MaterialId" = {request.MaterialId} FOR SHARE""")
                    .ToListAsync(cancellationToken);
                if (batches.Count == 0)
                {
                    return AdministrationResult.Invalid<MovementResponse>("batchId", "The batch does not exist for this material.");
                }

                batch = batches[0];
                if (!batch.IsActive && !StockRules.AllowedWhenInactive(quantity))
                {
                    return AdministrationResult.Conflict<MovementResponse>(InventoryMovementErrorCodes.BatchInactive);
                }
            }
            else if (request.BatchId is not null)
            {
                return AdministrationResult.Invalid<MovementResponse>("batchId", "The material doesn't track batches: no batch may be given.");
            }

            string? orderNumber = null;
            if (request.OrderId is { } orderId)
            {
                // FOR SHARE: the order can't be cancelled between this check and the commit.
                var orders = await db.Database.SqlQuery<LockedOrderRow>(
                    $"""SELECT "Number", "Status" FROM orders.orders WHERE "Id" = {orderId} FOR SHARE""")
                    .ToListAsync(cancellationToken);
                if (orders.Count == 0)
                {
                    return AdministrationResult.Invalid<MovementResponse>("orderId", "The order does not exist.");
                }

                var order = orders[0];
                if (order.Status == OrderStatuses.Cancelled)
                {
                    return AdministrationResult.Conflict<MovementResponse>(InventoryMovementErrorCodes.OrderCancelled);
                }

                orderNumber = order.Number;
            }

            // Read under the material lock: no other movement of this material can commit until this one does.
            var materialBalance = await BalanceAsync(movement => movement.MaterialId == request.MaterialId, cancellationToken);
            if (!StockRules.IsAllowedBalance(materialBalance + quantity))
            {
                return AdministrationResult.Conflict<MovementResponse>(InventoryMovementErrorCodes.InsufficientStock);
            }

            if (request.BatchId is { } batchId
                && !StockRules.IsAllowedBalance(await BalanceAsync(movement => movement.BatchId == batchId, cancellationToken) + quantity))
            {
                return AdministrationResult.Conflict<MovementResponse>(InventoryMovementErrorCodes.InsufficientBatchStock);
            }

            var movement = new InventoryMovement
            {
                Id = Guid.NewGuid(),
                Type = request.Type,
                MaterialId = request.MaterialId,
                BatchId = request.BatchId,
                Quantity = quantity,
                MovementDate = movementDate,
                OrderId = request.OrderId,
                Reason = Clean(request.Reason),
                CreatedAt = timeProvider.GetUtcNow().UtcDateTime,
                CreatedByUserId = userId,
                IdempotencyKey = idempotencyKey,
                RequestFingerprint = fingerprint,
            };
            db.Add(movement);
            audit.Add(AuditActions.InventoryMovementRecorded, AuditEntityTypes.InventoryMovement, movement.Id.ToString(), new Dictionary<string, object?>
            {
                ["type"] = movement.Type,
                ["materialId"] = movement.MaterialId,
                ["materialCode"] = material.Code,
                ["batchId"] = movement.BatchId,
                ["lotNumber"] = batch?.LotNumber,
                ["quantity"] = movement.Quantity,
                ["movementDate"] = movement.MovementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["orderId"] = movement.OrderId,
                ["orderNumber"] = orderNumber,
                ["reason"] = movement.Reason,
            });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: InventoryMovementConfiguration.IdempotencyIndexName })
            {
                // Not reachable while the key is checked under the material lock, unless the key was used for another material.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await ReplayAsync(idempotencyKey, fingerprint, userId, cancellationToken)
                    ?? throw new InvalidOperationException("The idempotency key was taken, but no movement with it exists.");
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { ConstraintName: InventoryMovementConfiguration.MaterialStockConstraintName or InventoryMovementConfiguration.BatchStockConstraintName } database)
            {
                // Not reachable while the material is locked and the balances checked first; the database guards are final.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return AdministrationResult.Conflict<MovementResponse>(database.ConstraintName == InventoryMovementConfiguration.MaterialStockConstraintName
                    ? InventoryMovementErrorCodes.InsufficientStock
                    : InventoryMovementErrorCodes.InsufficientBatchStock);
            }

            await transaction.CommitAsync(cancellationToken);
            movementId = movement.Id;
        }

        db.ChangeTracker.Clear();
        return await GetAsync(movementId, cancellationToken);
    }

    // ---- Material configuration (called by MaterialService under the material row lock) --------------

    /// <summary>
    /// Checks a material configuration change against the material's recorded movements (call with the
    /// material row locked <c>FOR UPDATE</c>): batch tracking and the unit never change once movements exist,
    /// and the unit's decimals may only drop to a precision every recorded quantity already has.
    /// </summary>
    /// <returns>Null when the change is allowed; otherwise the 409 error code.</returns>
    internal async Task<string?> CheckConfigurationChangeAsync(Material current, bool tracksBatches, string unit, int quantityDecimals, CancellationToken cancellationToken)
    {
        var history = db.Set<InventoryMovement>().Where(movement => movement.MaterialId == current.Id);
        if ((current.TracksBatches != tracksBatches || current.Unit != unit) && await history.AnyAsync(cancellationToken))
        {
            return InventoryMovementErrorCodes.MaterialHasMovements;
        }

        if (quantityDecimals < current.QuantityDecimals
            && await history.AnyAsync(movement => movement.Quantity != Math.Round(movement.Quantity, quantityDecimals), cancellationToken))
        {
            return InventoryMovementErrorCodes.QuantityDecimalsIncompatible;
        }

        return null;
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private async Task<decimal> BalanceAsync(System.Linq.Expressions.Expression<Func<InventoryMovement, bool>> scope, CancellationToken cancellationToken) =>
        await db.Set<InventoryMovement>().Where(scope).SumAsync(movement => (decimal?)movement.Quantity, cancellationToken) ?? 0m;

    /// <summary>The movement for a repeated key, or 409 for a reused key; null when the key is new.</summary>
    private async Task<AdministrationResult<MovementResponse>?> ReplayAsync(Guid idempotencyKey, string fingerprint, Guid userId, CancellationToken cancellationToken)
    {
        var original = await db.Set<InventoryMovement>().AsNoTracking()
            .Where(movement => movement.IdempotencyKey == idempotencyKey)
            .Select(movement => new { movement.Id, movement.RequestFingerprint, movement.CreatedByUserId })
            .SingleOrDefaultAsync(cancellationToken);
        if (original is null)
        {
            return null;
        }

        return original.CreatedByUserId == userId && original.RequestFingerprint == fingerprint
            ? await GetAsync(original.Id, cancellationToken)
            : AdministrationResult.Conflict<MovementResponse>(InventoryMovementErrorCodes.IdempotencyKeyReused);
    }

    /// <summary>SHA-256 of the normalized request (quantity without trailing zeros, trimmed reason), so a retry matches its original.</summary>
    private static string Fingerprint(RecordMovementRequest request)
    {
        var canonical = new
        {
            request.Type,
            request.MaterialId,
            request.BatchId,
            Quantity = request.Quantity.ToString("0.############################", CultureInfo.InvariantCulture),
            request.MovementDate,
            request.OrderId,
            Reason = Clean(request.Reason),
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, FingerprintJson))));
    }

    private IQueryable<MovementRow> Project(IQueryable<InventoryMovement> query) =>
        query.Select(movement => new MovementRow
        {
            Id = movement.Id,
            Type = movement.Type,
            MaterialId = movement.MaterialId,
            MaterialCode = movement.Material!.Code,
            MaterialName = movement.Material.Name,
            Unit = movement.Material.Unit,
            QuantityDecimals = movement.Material.QuantityDecimals,
            BatchId = movement.BatchId,
            LotNumber = movement.Batch == null ? null : movement.Batch.LotNumber,
            ExpiryDate = movement.Batch == null ? null : movement.Batch.ExpiryDate,
            Quantity = movement.Quantity,
            MovementDate = movement.MovementDate,
            OrderId = movement.OrderId,
            OrderNumber = db.Set<Order>().Where(order => order.Id == movement.OrderId).Select(order => order.Number).FirstOrDefault(),
            Reason = movement.Reason,
            CreatedAt = movement.CreatedAt,
            CreatedByUserId = movement.CreatedByUserId,
        });

    private static MovementResponse ToResponse(MovementRow row) => new(
        row.Id,
        row.Type,
        new MovementMaterialReference(row.MaterialId, row.MaterialCode, row.MaterialName, row.Unit),
        row.BatchId is { } batchId ? new MovementBatchReference(batchId, row.LotNumber!, row.ExpiryDate) : null,
        MaterialQuantities.AtScale(row.Quantity, row.QuantityDecimals),
        row.MovementDate,
        row.OrderId is { } orderId ? new MovementOrderReference(orderId, row.OrderNumber!) : null,
        row.Reason,
        row.CreatedAt,
        row.CreatedByUserId);

    private static StockResponse ToStock(StockRow row) => new(
        new MovementMaterialReference(row.Id, row.Code, row.Name, row.Unit),
        row.QuantityDecimals,
        row.TracksBatches,
        row.IsActive,
        MaterialQuantities.AtScale(row.Quantity, row.QuantityDecimals),
        row.MinimumQuantity is { } minimum ? MaterialQuantities.AtScale(minimum, row.QuantityDecimals) : null,
        StockRules.IsBelowMinimum(row.Quantity, row.MinimumQuantity));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class LockedMaterialRow
    {
        public string Code { get; set; } = string.Empty;

        public bool TracksBatches { get; set; }

        public int QuantityDecimals { get; set; }

        public bool IsActive { get; set; }
    }

    private sealed class LockedBatchRow
    {
        public string LotNumber { get; set; } = string.Empty;

        public bool IsActive { get; set; }
    }

    private sealed class LockedOrderRow
    {
        public string Number { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;
    }

    private sealed class MovementRow
    {
        public Guid Id { get; init; }

        public string Type { get; init; } = string.Empty;

        public Guid MaterialId { get; init; }

        public string MaterialCode { get; init; } = string.Empty;

        public string MaterialName { get; init; } = string.Empty;

        public string Unit { get; init; } = string.Empty;

        public int QuantityDecimals { get; init; }

        public Guid? BatchId { get; init; }

        public string? LotNumber { get; init; }

        public DateOnly? ExpiryDate { get; init; }

        public decimal Quantity { get; init; }

        public DateOnly MovementDate { get; init; }

        public Guid? OrderId { get; init; }

        public string? OrderNumber { get; init; }

        public string? Reason { get; init; }

        public DateTime CreatedAt { get; init; }

        public Guid CreatedByUserId { get; init; }
    }

    private sealed class StockRow
    {
        public Guid Id { get; init; }

        public string Code { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;

        public string Unit { get; init; } = string.Empty;

        public int QuantityDecimals { get; init; }

        public bool TracksBatches { get; init; }

        public bool IsActive { get; init; }

        public decimal? MinimumQuantity { get; init; }

        public decimal Quantity { get; init; }
    }
}
