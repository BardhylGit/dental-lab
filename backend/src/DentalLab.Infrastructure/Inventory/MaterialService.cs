using DentalLab.Application.Audit;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Application.Inventory;
using DentalLab.Domain.Common;
using DentalLab.Domain.Inventory;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Infrastructure.Inventory;

/// <summary>
/// Materials, their categories, optional costs and batches (T28, D017). Every change is saved by one
/// <c>SaveChanges</c> together with its audit entry. A stale <c>version</c> is a 409
/// <c>concurrency_conflict</c> (raised by EF Core and mapped by the API).
/// </summary>
/// <remarks>
/// The cost is returned only when the caller may see it (<c>includeCost</c>, decided by the API from
/// <c>Materials.ViewCost</c>) and is changed only through <see cref="UpdateCostAsync"/>, whose audit action
/// (<see cref="AuditActions.MaterialCostUpdated"/>) is protected by <c>Materials.ViewCost</c>; the other
/// material audit entries never contain a cost. There is no stock, movement or consumption here (T29).
/// </remarks>
public sealed class MaterialService(DentalLabDbContext db, AuditLog audit, InventoryMovementService movements)
{
    // ---- Categories -------------------------------------------------------------------------------

    public async Task<IReadOnlyList<MaterialCategoryResponse>> ListCategoriesAsync(CancellationToken cancellationToken) =>
        await db.Set<MaterialCategory>().AsNoTracking()
            .OrderBy(category => category.Name)
            .ThenBy(category => category.Id)
            .Select(category => new MaterialCategoryResponse(
                category.Id,
                category.Name,
                db.Set<Material>().Count(material => material.CategoryId == category.Id),
                category.Version))
            .ToListAsync(cancellationToken);

    public async Task<AdministrationResult<MaterialCategoryResponse>> CreateCategoryAsync(CreateMaterialCategoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var category = new MaterialCategory { Id = Guid.NewGuid(), Name = request.Name.Trim(), NormalizedName = InventoryFormats.NormalizeName(request.Name) };
        if (await db.Set<MaterialCategory>().AnyAsync(row => row.NormalizedName == category.NormalizedName, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialCategoryResponse>(InventoryErrorCodes.MaterialCategoryNameTaken);
        }

        db.Add(category);
        audit.Add(AuditActions.MaterialCategoryCreated, AuditEntityTypes.MaterialCategory, category.Id.ToString(), new Dictionary<string, object?> { ["name"] = category.Name });
        if (!await InventoryPersistence.TrySaveAsync(db, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialCategoryResponse>(InventoryErrorCodes.MaterialCategoryNameTaken);
        }

        return await CategoryAsync(category.Id, cancellationToken);
    }

    public async Task<AdministrationResult<MaterialCategoryResponse>> UpdateCategoryAsync(Guid id, UpdateMaterialCategoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var category = await db.Set<MaterialCategory>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (category is null)
        {
            return AdministrationResult.NotFound<MaterialCategoryResponse>();
        }

        db.Entry(category).Property(row => row.Version).OriginalValue = request.Version;
        var name = request.Name.Trim();
        var normalized = InventoryFormats.NormalizeName(name);
        if (normalized != category.NormalizedName
            && await db.Set<MaterialCategory>().AnyAsync(row => row.NormalizedName == normalized && row.Id != id, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialCategoryResponse>(InventoryErrorCodes.MaterialCategoryNameTaken);
        }

        if (name != category.Name)
        {
            audit.Add(AuditActions.MaterialCategoryUpdated, AuditEntityTypes.MaterialCategory, id.ToString(), new Dictionary<string, object?> { ["name"] = AuditLog.Change(category.Name, name) });
            category.Name = name;
            category.NormalizedName = normalized;
        }

        db.Entry(category).State = EntityState.Modified;
        if (!await InventoryPersistence.TrySaveAsync(db, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialCategoryResponse>(InventoryErrorCodes.MaterialCategoryNameTaken);
        }

        return await CategoryAsync(id, cancellationToken);
    }

    /// <summary>Deletes a category without materials; 409 <c>material_category_in_use</c> otherwise.</summary>
    public async Task<AdministrationResult<Done>> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken)
    {
        var category = await db.Set<MaterialCategory>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (category is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        if (await db.Set<Material>().AnyAsync(material => material.CategoryId == id, cancellationToken))
        {
            return AdministrationResult.Conflict<Done>(InventoryErrorCodes.MaterialCategoryInUse);
        }

        audit.Add(AuditActions.MaterialCategoryDeleted, AuditEntityTypes.MaterialCategory, id.ToString(), new Dictionary<string, object?> { ["name"] = category.Name });
        db.Remove(category);
        return await InventoryPersistence.TryDeleteAsync(db, InventoryErrorCodes.MaterialCategoryInUse, cancellationToken);
    }

    // ---- Materials --------------------------------------------------------------------------------

    public async Task<PagedResult<MaterialResponse>> ListAsync(PageRequest paging, MaterialListFilter filter, bool includeCost, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Material>().AsNoTracking();
        if (filter.IsActive is { } isActive)
        {
            query = query.Where(material => material.IsActive == isActive);
        }

        if (filter.CategoryId is { } categoryId)
        {
            query = query.Where(material => material.CategoryId == categoryId);
        }

        if (filter.SupplierId is { } supplierId)
        {
            query = query.Where(material => material.SupplierId == supplierId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + InventoryPersistence.EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(material => EF.Functions.ILike(material.Code, pattern, @"\") || EF.Functions.ILike(material.Name, pattern, @"\"));
        }

        var total = await query.CountAsync(cancellationToken);
        var page = await query
            .Include(material => material.Category)
            .Include(material => material.Supplier)
            .OrderBy(material => material.Name)
            .ThenBy(material => material.Code)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<MaterialResponse>([.. page.Select(material => ToResponse(material, includeCost))], paging.Page, paging.PageSize, total);
    }

    public async Task<AdministrationResult<MaterialResponse>> GetAsync(Guid id, bool includeCost, CancellationToken cancellationToken)
    {
        var material = await db.Set<Material>().AsNoTracking()
            .Include(row => row.Category)
            .Include(row => row.Supplier)
            .SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        return material is null ? AdministrationResult.NotFound<MaterialResponse>() : AdministrationResult.Ok(ToResponse(material, includeCost));
    }

    public async Task<AdministrationResult<MaterialResponse>> CreateAsync(CreateMaterialRequest request, bool includeCost, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var material = new Material
        {
            Id = Guid.NewGuid(),
            Code = InventoryFormats.NormalizeCode(request.Code),
            Name = request.Name.Trim(),
            Unit = request.Unit.Trim(),
            QuantityDecimals = request.QuantityDecimals,
            MinimumQuantity = request.MinimumQuantity,
            CategoryId = request.CategoryId,
            SupplierId = request.SupplierId,
            TracksBatches = request.TracksBatches,
            IsActive = true,
        };

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var category = await CategoryNameAsync(request.CategoryId, cancellationToken);
        if (request.CategoryId is not null && category is null)
        {
            return AdministrationResult.Invalid<MaterialResponse>("categoryId", "The category does not exist.");
        }

        var supplier = await CheckSupplierAsync<MaterialResponse>(request.SupplierId, null, cancellationToken);
        if (supplier.Error is not null)
        {
            return supplier.Error;
        }

        if (await CodeTakenAsync(material.Code, null, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialResponse>(InventoryErrorCodes.MaterialCodeTaken);
        }

        db.Add(material);
        audit.Add(AuditActions.MaterialCreated, AuditEntityTypes.Material, material.Id.ToString(), new Dictionary<string, object?>
        {
            ["code"] = material.Code,
            ["name"] = material.Name,
            ["unit"] = material.Unit,
            ["quantityDecimals"] = material.QuantityDecimals,
            ["minimumQuantity"] = material.MinimumQuantity,
            ["category"] = category,
            ["supplier"] = supplier.Name,
            ["tracksBatches"] = material.TracksBatches,
            ["isActive"] = true,
        });
        if (!await InventoryPersistence.TrySaveAsync(db, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialResponse>(InventoryErrorCodes.MaterialCodeTaken);
        }

        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetAsync(material.Id, includeCost, cancellationToken);
    }

    /// <summary>
    /// Replaces the material data, including activation and batch tracking. The cost is not touched.
    /// Batch tracking can't be turned off while the material has batches (409 <c>material_has_batches</c>):
    /// the material row is locked first, so a concurrent batch creation either sees the new setting or is
    /// counted here. Since T29, batch tracking and the unit can't change once the material has movements
    /// (409 <c>material_has_movements</c>), and the unit's decimals can't drop below the precision of a
    /// recorded quantity (409 <c>material_quantity_decimals_incompatible</c>); movement recording takes the
    /// same material lock.
    /// </summary>
    public async Task<AdministrationResult<MaterialResponse>> UpdateAsync(Guid id, UpdateMaterialRequest request, bool includeCost, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockMaterialAsync(id, cancellationToken);

        var material = await db.Set<Material>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (material is null)
        {
            return AdministrationResult.NotFound<MaterialResponse>();
        }

        db.Entry(material).Property(row => row.Version).OriginalValue = request.Version;

        var category = await CategoryNameAsync(request.CategoryId, cancellationToken);
        if (request.CategoryId is not null && category is null)
        {
            return AdministrationResult.Invalid<MaterialResponse>("categoryId", "The category does not exist.");
        }

        var supplier = await CheckSupplierAsync<MaterialResponse>(request.SupplierId, material.SupplierId, cancellationToken);
        if (supplier.Error is not null)
        {
            return supplier.Error;
        }

        var code = InventoryFormats.NormalizeCode(request.Code);
        if (code != material.Code && await CodeTakenAsync(code, id, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialResponse>(InventoryErrorCodes.MaterialCodeTaken);
        }

        if (material.TracksBatches && !request.TracksBatches
            && await db.Set<MaterialBatch>().AnyAsync(batch => batch.MaterialId == id, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialResponse>(InventoryErrorCodes.MaterialHasBatches);
        }

        // T29: under the same material lock as movement recording, so the ledger can't change meanwhile.
        if (await movements.CheckConfigurationChangeAsync(material, request.TracksBatches, request.Unit.Trim(), request.QuantityDecimals, cancellationToken) is { } historyConflict)
        {
            return AdministrationResult.Conflict<MaterialResponse>(historyConflict);
        }

        var changes = new Dictionary<string, object?>();
        void Track<T>(string field, T current, T updated, Action<T> assign)
        {
            if (!EqualityComparer<T>.Default.Equals(current, updated))
            {
                changes[field] = AuditLog.Change(current, updated);
                assign(updated);
            }
        }

        Track("code", material.Code, code, value => material.Code = value);
        Track("name", material.Name, request.Name.Trim(), value => material.Name = value);
        Track("unit", material.Unit, request.Unit.Trim(), value => material.Unit = value);
        Track("quantityDecimals", material.QuantityDecimals, request.QuantityDecimals, value => material.QuantityDecimals = value);
        Track("minimumQuantity", material.MinimumQuantity, request.MinimumQuantity, value => material.MinimumQuantity = value);
        if (material.CategoryId != request.CategoryId)
        {
            changes["category"] = AuditLog.Change(await CategoryNameAsync(material.CategoryId, cancellationToken), category);
            material.CategoryId = request.CategoryId;
        }

        if (material.SupplierId != request.SupplierId)
        {
            changes["supplier"] = AuditLog.Change(await SupplierNameAsync(material.SupplierId, cancellationToken), supplier.Name);
            material.SupplierId = request.SupplierId;
        }

        Track("tracksBatches", material.TracksBatches, request.TracksBatches, value => material.TracksBatches = value);
        Track("isActive", material.IsActive, request.IsActive, value => material.IsActive = value);

        // Always written with the client's version as the expected xmin (a stale version is a 409 even
        // when nothing changed). Only real changes are audited.
        db.Entry(material).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            audit.Add(AuditActions.MaterialUpdated, AuditEntityTypes.Material, id.ToString(), changes);
        }

        if (!await InventoryPersistence.TrySaveAsync(db, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialResponse>(InventoryErrorCodes.MaterialCodeTaken);
        }

        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetAsync(id, includeCost, cancellationToken);
    }

    /// <summary>
    /// Deletes a material nothing refers to. A material with batches or inventory movements (T29)
    /// is never deleted: 409 <c>material_has_history</c>; deactivate it instead.
    /// </summary>
    public async Task<AdministrationResult<Done>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var material = await db.Set<Material>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (material is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        if (await db.Set<MaterialBatch>().AnyAsync(batch => batch.MaterialId == id, cancellationToken)
            || await db.Set<InventoryMovement>().AnyAsync(movement => movement.MaterialId == id, cancellationToken))
        {
            return AdministrationResult.Conflict<Done>(InventoryErrorCodes.MaterialHasHistory);
        }

        audit.Add(AuditActions.MaterialDeleted, AuditEntityTypes.Material, id.ToString(), new Dictionary<string, object?> { ["code"] = material.Code, ["name"] = material.Name });
        db.Remove(material);
        return await InventoryPersistence.TryDeleteAsync(db, InventoryErrorCodes.MaterialHasHistory, cancellationToken);
    }

    /// <summary>
    /// Sets the material's informational cost, or removes it (both values null; a removed cost is
    /// "missing", never zero). The material row is written too, so the material's version guards both
    /// the material data and its cost. The audit entry is protected by <c>Materials.ViewCost</c>.
    /// </summary>
    public async Task<AdministrationResult<MaterialResponse>> UpdateCostAsync(Guid id, UpdateMaterialCostRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var material = await db.Set<Material>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (material is null)
        {
            return AdministrationResult.NotFound<MaterialResponse>();
        }

        db.Entry(material).Property(row => row.Version).OriginalValue = request.Version;
        if (material.CostAmount != request.Amount || material.CostCurrency != request.Currency)
        {
            audit.Add(AuditActions.MaterialCostUpdated, AuditEntityTypes.Material, id.ToString(), new Dictionary<string, object?>
            {
                ["amount"] = AuditLog.Change(CostAtScale(material.CostAmount, material.CostCurrency), request.Amount),
                ["currency"] = AuditLog.Change(material.CostCurrency, request.Currency),
            });
            material.CostAmount = request.Amount;
            material.CostCurrency = request.Currency;
        }

        db.Entry(material).State = EntityState.Modified;
        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(id, includeCost: true, cancellationToken);
    }

    // ---- Batches ----------------------------------------------------------------------------------

    /// <summary>The material's batches, by expiry date (without expiry last), then lot number.</summary>
    public async Task<AdministrationResult<IReadOnlyList<MaterialBatchResponse>>> ListBatchesAsync(Guid materialId, MaterialBatchListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);

        if (!await db.Set<Material>().AnyAsync(material => material.Id == materialId, cancellationToken))
        {
            return AdministrationResult.NotFound<IReadOnlyList<MaterialBatchResponse>>();
        }

        var query = db.Set<MaterialBatch>().AsNoTracking().Where(batch => batch.MaterialId == materialId);
        if (filter.IsActive is { } isActive)
        {
            query = query.Where(batch => batch.IsActive == isActive);
        }

        var batches = await query
            .OrderBy(batch => batch.ExpiryDate == null)
            .ThenBy(batch => batch.ExpiryDate)
            .ThenBy(batch => batch.LotNumber)
            .Select(batch => ToResponse(batch))
            .ToListAsync(cancellationToken);
        return AdministrationResult.Ok<IReadOnlyList<MaterialBatchResponse>>(batches);
    }

    public async Task<AdministrationResult<MaterialBatchResponse>> GetBatchAsync(Guid materialId, Guid id, CancellationToken cancellationToken)
    {
        var batch = await db.Set<MaterialBatch>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.MaterialId == materialId, cancellationToken);
        return batch is null ? AdministrationResult.NotFound<MaterialBatchResponse>() : AdministrationResult.Ok(ToResponse(batch));
    }

    /// <summary>
    /// Records a batch of a batch-tracked material (409 <c>material_not_batch_tracked</c> otherwise). The
    /// material row is read <c>FOR SHARE</c>, so batch tracking can't be turned off concurrently.
    /// </summary>
    public async Task<AdministrationResult<MaterialBatchResponse>> CreateBatchAsync(Guid materialId, CreateMaterialBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var tracks = await db.Database.SqlQuery<bool>(
            $"""SELECT "TracksBatches" AS "Value" FROM inventory.materials WHERE "Id" = {materialId} FOR SHARE""").ToListAsync(cancellationToken);
        if (tracks.Count == 0)
        {
            return AdministrationResult.NotFound<MaterialBatchResponse>();
        }

        if (!tracks[0])
        {
            return AdministrationResult.Conflict<MaterialBatchResponse>(InventoryErrorCodes.MaterialNotBatchTracked);
        }

        var batch = new MaterialBatch
        {
            Id = Guid.NewGuid(),
            MaterialId = materialId,
            LotNumber = request.LotNumber.Trim(),
            NormalizedLotNumber = InventoryFormats.NormalizeName(request.LotNumber),
            ExpiryDate = request.ExpiryDate,
            IsActive = true,
        };
        if (await LotTakenAsync(materialId, batch.NormalizedLotNumber, null, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialBatchResponse>(InventoryErrorCodes.BatchLotTaken);
        }

        db.Add(batch);
        audit.Add(AuditActions.MaterialBatchCreated, AuditEntityTypes.MaterialBatch, batch.Id.ToString(), new Dictionary<string, object?>
        {
            ["materialId"] = materialId,
            ["lotNumber"] = batch.LotNumber,
            ["expiryDate"] = batch.ExpiryDate,
        });
        if (!await InventoryPersistence.TrySaveAsync(db, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialBatchResponse>(InventoryErrorCodes.BatchLotTaken);
        }

        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return await GetBatchAsync(materialId, batch.Id, cancellationToken);
    }

    /// <summary>Changes the lot number, expiry date or activation of a batch.</summary>
    public async Task<AdministrationResult<MaterialBatchResponse>> UpdateBatchAsync(Guid materialId, Guid id, UpdateMaterialBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var batch = await db.Set<MaterialBatch>().SingleOrDefaultAsync(row => row.Id == id && row.MaterialId == materialId, cancellationToken);
        if (batch is null)
        {
            return AdministrationResult.NotFound<MaterialBatchResponse>();
        }

        db.Entry(batch).Property(row => row.Version).OriginalValue = request.Version;
        var lot = request.LotNumber.Trim();
        var normalized = InventoryFormats.NormalizeName(lot);
        if (normalized != batch.NormalizedLotNumber && await LotTakenAsync(materialId, normalized, id, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialBatchResponse>(InventoryErrorCodes.BatchLotTaken);
        }

        var changes = new Dictionary<string, object?>();
        if (lot != batch.LotNumber)
        {
            changes["lotNumber"] = AuditLog.Change(batch.LotNumber, lot);
            batch.LotNumber = lot;
            batch.NormalizedLotNumber = normalized;
        }

        if (batch.ExpiryDate != request.ExpiryDate)
        {
            changes["expiryDate"] = AuditLog.Change(batch.ExpiryDate, request.ExpiryDate);
            batch.ExpiryDate = request.ExpiryDate;
        }

        if (batch.IsActive != request.IsActive)
        {
            changes["isActive"] = AuditLog.Change(batch.IsActive, request.IsActive);
            batch.IsActive = request.IsActive;
        }

        db.Entry(batch).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            changes["materialId"] = materialId;
            audit.Add(AuditActions.MaterialBatchUpdated, AuditEntityTypes.MaterialBatch, id.ToString(), changes);
        }

        if (!await InventoryPersistence.TrySaveAsync(db, cancellationToken))
        {
            return AdministrationResult.Conflict<MaterialBatchResponse>(InventoryErrorCodes.BatchLotTaken);
        }

        db.ChangeTracker.Clear();
        return await GetBatchAsync(materialId, id, cancellationToken);
    }

    /// <summary>
    /// Deletes a batch nothing refers to. From T29, inventory movements reference batches with a restricting
    /// foreign key: such a batch is never deleted (409 <c>batch_has_history</c>); deactivate it instead.
    /// </summary>
    public async Task<AdministrationResult<Done>> DeleteBatchAsync(Guid materialId, Guid id, CancellationToken cancellationToken)
    {
        var batch = await db.Set<MaterialBatch>().SingleOrDefaultAsync(row => row.Id == id && row.MaterialId == materialId, cancellationToken);
        if (batch is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        audit.Add(AuditActions.MaterialBatchDeleted, AuditEntityTypes.MaterialBatch, id.ToString(), new Dictionary<string, object?>
        {
            ["materialId"] = materialId,
            ["lotNumber"] = batch.LotNumber,
        });
        db.Remove(batch);
        return await InventoryPersistence.TryDeleteAsync(db, InventoryErrorCodes.BatchHasHistory, cancellationToken);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private async Task<AdministrationResult<MaterialCategoryResponse>> CategoryAsync(Guid id, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var category = (await ListCategoriesAsync(cancellationToken)).SingleOrDefault(row => row.Id == id);
        return category is null ? AdministrationResult.NotFound<MaterialCategoryResponse>() : AdministrationResult.Ok(category);
    }

    private Task<int> LockMaterialAsync(Guid id, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync($"""SELECT 1 FROM inventory.materials WHERE "Id" = {id} FOR UPDATE""", cancellationToken);

    private async Task<string?> CategoryNameAsync(Guid? categoryId, CancellationToken cancellationToken) =>
        categoryId is null
            ? null
            : await db.Set<MaterialCategory>().Where(category => category.Id == categoryId).Select(category => category.Name).SingleOrDefaultAsync(cancellationToken);

    private async Task<string?> SupplierNameAsync(Guid? supplierId, CancellationToken cancellationToken) =>
        supplierId is null
            ? null
            : await db.Set<Supplier>().Where(supplier => supplier.Id == supplierId).Select(supplier => supplier.Name).SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Checks the requested supplier: it must exist, and a newly assigned supplier must be active (its row is
    /// read <c>FOR SHARE</c>, so it can't be deactivated until the material is saved). Keeping an existing
    /// supplier that was deactivated later is allowed.
    /// </summary>
    private async Task<(string? Name, AdministrationResult<T>? Error)> CheckSupplierAsync<T>(Guid? supplierId, Guid? currentSupplierId, CancellationToken cancellationToken)
    {
        if (supplierId is null)
        {
            return (null, null);
        }

        var rows = await db.Database.SqlQuery<SupplierRow>(
            $"""SELECT "Name", "IsActive" FROM inventory.suppliers WHERE "Id" = {supplierId} FOR SHARE""").ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return (null, AdministrationResult.Invalid<T>("supplierId", "The supplier does not exist."));
        }

        return !rows[0].IsActive && supplierId != currentSupplierId
            ? (null, AdministrationResult.Conflict<T>(InventoryErrorCodes.SupplierInactive))
            : (rows[0].Name, null);
    }

    private Task<bool> CodeTakenAsync(string code, Guid? exceptId, CancellationToken cancellationToken) =>
        db.Set<Material>().AnyAsync(material => material.Code == code && material.Id != exceptId, cancellationToken);

    private Task<bool> LotTakenAsync(Guid materialId, string normalizedLot, Guid? exceptId, CancellationToken cancellationToken) =>
        db.Set<MaterialBatch>().AnyAsync(batch => batch.MaterialId == materialId && batch.NormalizedLotNumber == normalizedLot && batch.Id != exceptId, cancellationToken);

    private static MaterialResponse ToResponse(Material material, bool includeCost) => new(
        material.Id,
        material.Code,
        material.Name,
        material.Unit,
        material.QuantityDecimals,
        material.MinimumQuantity is { } minimum ? MaterialQuantities.AtScale(minimum, material.QuantityDecimals) : null,
        material.Category is null ? null : new MaterialCategoryReference(material.Category.Id, material.Category.Name),
        material.Supplier is null ? null : new SupplierReference(material.Supplier.Id, material.Supplier.Name),
        material.TracksBatches,
        material.IsActive,
        includeCost ? new MaterialCost(CostAtScale(material.CostAmount, material.CostCurrency), material.CostCurrency) : null,
        material.Version);

    private static MaterialBatchResponse ToResponse(MaterialBatch batch) =>
        new(batch.Id, batch.MaterialId, batch.LotNumber, batch.ExpiryDate, batch.IsActive, batch.Version);

    /// <summary>The cost at its currency's scale (an ALL cost without decimals), or null when missing.</summary>
    private static decimal? CostAtScale(decimal? amount, string? currency) =>
        amount is { } value && currency is not null ? Currencies.AtScale(currency, value) : null;

    private sealed class SupplierRow
    {
        public string Name { get; set; } = string.Empty;

        public bool IsActive { get; set; }
    }
}

/// <summary>Save helpers shared by the materials module's services.</summary>
internal static class InventoryPersistence
{
    /// <summary>Saves; false when a concurrent request took the same unique value (code, name or lot number).</summary>
    public static async Task<bool> TrySaveAsync(DentalLabDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Saves a deletion; a foreign-key violation means other records refer to the row.</summary>
    public static async Task<AdministrationResult<Done>> TryDeleteAsync(DentalLabDbContext db, string referencedCode, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return AdministrationResult.Ok(default(Done));
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            db.ChangeTracker.Clear();
            return AdministrationResult.Conflict<Done>(referencedCode);
        }
    }

    public static string EscapeLike(string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);
}
