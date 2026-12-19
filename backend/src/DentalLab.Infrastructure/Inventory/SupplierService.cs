using DentalLab.Application.Audit;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Application.Inventory;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Inventory;

/// <summary>
/// Suppliers of materials (T28). Every change is saved by one <c>SaveChanges</c> together with its audit
/// entry; a stale <c>version</c> is a 409 <c>concurrency_conflict</c>. A supplier referenced by materials
/// is never deleted (409 <c>supplier_has_history</c>); it is deactivated instead. Contact data (phone,
/// email, address) is audited only as "changed", never with its values.
/// </summary>
public sealed class SupplierService(DentalLabDbContext db, AuditLog audit)
{
    public async Task<PagedResult<SupplierResponse>> ListAsync(PageRequest paging, SupplierListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Supplier>().AsNoTracking();
        if (filter.IsActive is { } isActive)
        {
            query = query.Where(supplier => supplier.IsActive == isActive);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + InventoryPersistence.EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(supplier =>
                EF.Functions.ILike(supplier.Name, pattern, @"\")
                || (supplier.Phone != null && EF.Functions.ILike(supplier.Phone, pattern, @"\"))
                || (supplier.Email != null && EF.Functions.ILike(supplier.Email, pattern, @"\")));
        }

        var total = await query.CountAsync(cancellationToken);
        var page = await query
            .OrderBy(supplier => supplier.Name)
            .ThenBy(supplier => supplier.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(supplier => ToResponse(supplier))
            .ToListAsync(cancellationToken);

        return new PagedResult<SupplierResponse>(page, paging.Page, paging.PageSize, total);
    }

    public async Task<AdministrationResult<SupplierResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var supplier = await db.Set<Supplier>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        return supplier is null ? AdministrationResult.NotFound<SupplierResponse>() : AdministrationResult.Ok(ToResponse(supplier));
    }

    public async Task<AdministrationResult<SupplierResponse>> CreateAsync(CreateSupplierRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var supplier = new Supplier
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            NormalizedName = InventoryFormats.NormalizeName(request.Name),
            Phone = InventoryFormats.Optional(request.Phone),
            Email = InventoryFormats.Optional(request.Email),
            Address = InventoryFormats.Optional(request.Address),
            IsActive = true,
        };
        if (await NameTakenAsync(supplier.NormalizedName, null, cancellationToken))
        {
            return AdministrationResult.Conflict<SupplierResponse>(InventoryErrorCodes.SupplierNameTaken);
        }

        db.Add(supplier);
        audit.Add(AuditActions.SupplierCreated, AuditEntityTypes.Supplier, supplier.Id.ToString(), new Dictionary<string, object?> { ["name"] = supplier.Name, ["isActive"] = true });
        if (!await InventoryPersistence.TrySaveAsync(db, cancellationToken))
        {
            return AdministrationResult.Conflict<SupplierResponse>(InventoryErrorCodes.SupplierNameTaken);
        }

        db.ChangeTracker.Clear();
        return await GetAsync(supplier.Id, cancellationToken);
    }

    /// <summary>Replaces the supplier's data, including activation (an inactive supplier can't be newly assigned to a material).</summary>
    public async Task<AdministrationResult<SupplierResponse>> UpdateAsync(Guid id, UpdateSupplierRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var supplier = await db.Set<Supplier>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (supplier is null)
        {
            return AdministrationResult.NotFound<SupplierResponse>();
        }

        db.Entry(supplier).Property(row => row.Version).OriginalValue = request.Version;
        var name = request.Name.Trim();
        var normalized = InventoryFormats.NormalizeName(name);
        if (normalized != supplier.NormalizedName && await NameTakenAsync(normalized, id, cancellationToken))
        {
            return AdministrationResult.Conflict<SupplierResponse>(InventoryErrorCodes.SupplierNameTaken);
        }

        var changes = new Dictionary<string, object?>();
        if (name != supplier.Name)
        {
            changes["name"] = AuditLog.Change(supplier.Name, name);
            supplier.Name = name;
            supplier.NormalizedName = normalized;
        }

        void TrackContact(string field, string? current, string? updated, Action<string?> assign)
        {
            if (current != updated)
            {
                changes[field + "Changed"] = true;
                assign(updated);
            }
        }

        TrackContact("phone", supplier.Phone, InventoryFormats.Optional(request.Phone), value => supplier.Phone = value);
        TrackContact("email", supplier.Email, InventoryFormats.Optional(request.Email), value => supplier.Email = value);
        TrackContact("address", supplier.Address, InventoryFormats.Optional(request.Address), value => supplier.Address = value);
        if (supplier.IsActive != request.IsActive)
        {
            changes["isActive"] = AuditLog.Change(supplier.IsActive, request.IsActive);
            supplier.IsActive = request.IsActive;
        }

        db.Entry(supplier).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            audit.Add(AuditActions.SupplierUpdated, AuditEntityTypes.Supplier, id.ToString(), changes);
        }

        if (!await InventoryPersistence.TrySaveAsync(db, cancellationToken))
        {
            return AdministrationResult.Conflict<SupplierResponse>(InventoryErrorCodes.SupplierNameTaken);
        }

        db.ChangeTracker.Clear();
        return await GetAsync(id, cancellationToken);
    }

    /// <summary>Deletes a supplier nothing refers to; 409 <c>supplier_has_history</c> otherwise (deactivate it instead).</summary>
    public async Task<AdministrationResult<Done>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var supplier = await db.Set<Supplier>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (supplier is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        if (await db.Set<Material>().AnyAsync(material => material.SupplierId == id, cancellationToken))
        {
            return AdministrationResult.Conflict<Done>(InventoryErrorCodes.SupplierHasHistory);
        }

        audit.Add(AuditActions.SupplierDeleted, AuditEntityTypes.Supplier, id.ToString(), new Dictionary<string, object?> { ["name"] = supplier.Name });
        db.Remove(supplier);
        return await InventoryPersistence.TryDeleteAsync(db, InventoryErrorCodes.SupplierHasHistory, cancellationToken);
    }

    private Task<bool> NameTakenAsync(string normalizedName, Guid? exceptId, CancellationToken cancellationToken) =>
        db.Set<Supplier>().AnyAsync(supplier => supplier.NormalizedName == normalizedName && supplier.Id != exceptId, cancellationToken);

    private static SupplierResponse ToResponse(Supplier supplier) =>
        new(supplier.Id, supplier.Name, supplier.Phone, supplier.Email, supplier.Address, supplier.IsActive, supplier.Version);
}
