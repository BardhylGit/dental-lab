using DentalLab.Application.Audit;
using DentalLab.Application.Common;
using DentalLab.Application.Customers;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Infrastructure.Customers;

/// <summary>
/// Customers and their dentist contacts (T10, D001). Every change is saved by one <c>SaveChanges</c>
/// together with its audit entry. A stale <c>version</c> is a 409 <c>concurrency_conflict</c> (raised
/// by EF Core and mapped by the API).
/// </summary>
/// <remarks>
/// Audit values are minimal: the currency and active flag as old/new values; names and contact data
/// (personal data for an independent dentist) only as "changed" flags.
/// Dentist contacts are always addressed through their customer: a dentist id under another
/// customer's id is "not found".
/// </remarks>
public sealed class CustomerService(DentalLabDbContext db, AuditLog audit)
{
    // ---- Customers --------------------------------------------------------------------------------

    public async Task<PagedResult<CustomerSummaryResponse>> ListAsync(PageRequest paging, CustomerListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Customer>().AsNoTracking();
        if (filter.IsActive is { } isActive)
        {
            query = query.Where(customer => customer.IsActive == isActive);
        }

        if (filter.Currency is { } currency)
        {
            query = query.Where(customer => customer.DefaultCurrency == currency);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(customer =>
                EF.Functions.ILike(customer.Name, pattern, @"\")
                || (customer.BusinessIdentifier != null && EF.Functions.ILike(customer.BusinessIdentifier, pattern, @"\"))
                || (customer.Phone != null && EF.Functions.ILike(customer.Phone, pattern, @"\"))
                || (customer.Email != null && EF.Functions.ILike(customer.Email, pattern, @"\"))
                || customer.Dentists.Any(dentist => EF.Functions.ILike(dentist.FullName, pattern, @"\")));
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(customer => customer.Name)
            .ThenBy(customer => customer.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(customer => new CustomerSummaryResponse(
                customer.Id,
                customer.Name,
                customer.BusinessIdentifier,
                customer.Phone,
                customer.Email,
                customer.DefaultCurrency,
                customer.IsActive,
                customer.Dentists.Count))
            .ToListAsync(cancellationToken);

        return new PagedResult<CustomerSummaryResponse>(items, paging.Page, paging.PageSize, total);
    }

    public async Task<AdministrationResult<CustomerResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var customer = await db.Set<Customer>().AsNoTracking()
            .Include(row => row.Dentists.OrderBy(dentist => dentist.FullName).ThenBy(dentist => dentist.Id))
            .SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        return customer is null ? AdministrationResult.NotFound<CustomerResponse>() : AdministrationResult.Ok(ToResponse(customer));
    }

    public async Task<AdministrationResult<CustomerResponse>> CreateAsync(CreateCustomerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var customer = new Customer
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            BusinessIdentifier = CustomerFormats.NormalizeBusinessIdentifier(request.BusinessIdentifier),
            Phone = Clean(request.Phone),
            Email = Clean(request.Email),
            Address = Clean(request.Address),
            DefaultCurrency = request.DefaultCurrency,
            IsActive = true,
        };

        if (await BusinessIdentifierTakenAsync(customer.BusinessIdentifier, null, cancellationToken))
        {
            return AdministrationResult.Conflict<CustomerResponse>(CustomerErrorCodes.BusinessIdentifierTaken);
        }

        db.Add(customer);
        audit.Add(AuditActions.CustomerCreated, AuditEntityTypes.Customer, customer.Id.ToString(), new Dictionary<string, object?>
        {
            ["defaultCurrency"] = customer.DefaultCurrency,
            ["isActive"] = true,
        });

        if (!await TrySaveAsync(cancellationToken))
        {
            return AdministrationResult.Conflict<CustomerResponse>(CustomerErrorCodes.BusinessIdentifierTaken);
        }

        return await ReloadAsync(customer.Id, cancellationToken);
    }

    /// <summary>Replaces the customer's fields, including activation. 409 <c>concurrency_conflict</c> for a stale <c>version</c>.</summary>
    public async Task<AdministrationResult<CustomerResponse>> UpdateAsync(Guid id, UpdateCustomerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var customer = await db.Set<Customer>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (customer is null)
        {
            return AdministrationResult.NotFound<CustomerResponse>();
        }

        db.Entry(customer).Property(row => row.Version).OriginalValue = request.Version;

        var businessIdentifier = CustomerFormats.NormalizeBusinessIdentifier(request.BusinessIdentifier);
        if (businessIdentifier != customer.BusinessIdentifier && await BusinessIdentifierTakenAsync(businessIdentifier, id, cancellationToken))
        {
            return AdministrationResult.Conflict<CustomerResponse>(CustomerErrorCodes.BusinessIdentifierTaken);
        }

        var changes = new Dictionary<string, object?>();
        void Flag(string field, string? current, string? updated, Action<string?> assign)
        {
            if (current != updated)
            {
                changes[field + "Changed"] = true;
                assign(updated);
            }
        }

        Flag("name", customer.Name, request.Name.Trim(), value => customer.Name = value!);
        Flag("businessIdentifier", customer.BusinessIdentifier, businessIdentifier, value => customer.BusinessIdentifier = value);
        Flag("phone", customer.Phone, Clean(request.Phone), value => customer.Phone = value);
        Flag("email", customer.Email, Clean(request.Email), value => customer.Email = value);
        Flag("address", customer.Address, Clean(request.Address), value => customer.Address = value);
        if (customer.DefaultCurrency != request.DefaultCurrency)
        {
            changes["defaultCurrency"] = AuditLog.Change(customer.DefaultCurrency, request.DefaultCurrency);
            customer.DefaultCurrency = request.DefaultCurrency;
        }

        if (customer.IsActive != request.IsActive)
        {
            changes["isActive"] = AuditLog.Change(customer.IsActive, request.IsActive);
            customer.IsActive = request.IsActive;
        }

        // Always written with the client's version as the expected xmin, so a stale version is a 409
        // even when nothing changed. Only real changes are audited.
        db.Entry(customer).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            audit.Add(AuditActions.CustomerUpdated, AuditEntityTypes.Customer, id.ToString(), changes);
        }

        if (!await TrySaveAsync(cancellationToken))
        {
            return AdministrationResult.Conflict<CustomerResponse>(CustomerErrorCodes.BusinessIdentifierTaken);
        }

        return await ReloadAsync(id, cancellationToken);
    }

    /// <summary>
    /// Deletes a customer that nothing refers to yet (for example one created by mistake), with its
    /// dentist contacts. A customer with history (any record referencing it or its dentists) is never
    /// deleted: 409 <c>customer_has_history</c>; deactivate it instead.
    /// </summary>
    public async Task<AdministrationResult<Done>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var customer = await db.Set<Customer>().Include(row => row.Dentists).SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (customer is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        audit.Add(AuditActions.CustomerDeleted, AuditEntityTypes.Customer, id.ToString(), new Dictionary<string, object?>
        {
            ["dentistCount"] = customer.Dentists.Count,
        });
        db.Remove(customer);

        return await TryDeleteAsync(CustomerErrorCodes.CustomerHasHistory, cancellationToken);
    }

    // ---- Dentist contacts -------------------------------------------------------------------------

    /// <summary>The customer's dentist contacts ordered by name; 404 for an unknown customer.</summary>
    public async Task<AdministrationResult<IReadOnlyList<DentistResponse>>> ListDentistsAsync(Guid customerId, bool? isActive, CancellationToken cancellationToken)
    {
        if (!await db.Set<Customer>().AnyAsync(customer => customer.Id == customerId, cancellationToken))
        {
            return AdministrationResult.NotFound<IReadOnlyList<DentistResponse>>();
        }

        var query = db.Set<Dentist>().AsNoTracking().Where(dentist => dentist.CustomerId == customerId);
        if (isActive is { } active)
        {
            query = query.Where(dentist => dentist.IsActive == active);
        }

        var dentists = await query.OrderBy(dentist => dentist.FullName).ThenBy(dentist => dentist.Id).ToListAsync(cancellationToken);
        return AdministrationResult.Ok<IReadOnlyList<DentistResponse>>([.. dentists.Select(ToResponse)]);
    }

    public async Task<AdministrationResult<DentistResponse>> GetDentistAsync(Guid customerId, Guid dentistId, CancellationToken cancellationToken)
    {
        var dentist = await db.Set<Dentist>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == dentistId && row.CustomerId == customerId, cancellationToken);
        return dentist is null ? AdministrationResult.NotFound<DentistResponse>() : AdministrationResult.Ok(ToResponse(dentist));
    }

    public async Task<AdministrationResult<DentistResponse>> CreateDentistAsync(Guid customerId, CreateDentistRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await db.Set<Customer>().AnyAsync(customer => customer.Id == customerId, cancellationToken))
        {
            return AdministrationResult.NotFound<DentistResponse>();
        }

        var dentist = new Dentist
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            FullName = request.FullName.Trim(),
            Phone = Clean(request.Phone),
            Email = Clean(request.Email),
            IsActive = true,
        };
        db.Add(dentist);
        audit.Add(AuditActions.DentistCreated, AuditEntityTypes.Dentist, dentist.Id.ToString(), new Dictionary<string, object?>
        {
            ["customerId"] = customerId,
            ["isActive"] = true,
        });
        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetDentistAsync(customerId, dentist.Id, cancellationToken);
    }

    /// <summary>Replaces the contact's fields, including activation. The contact never moves to another customer.</summary>
    public async Task<AdministrationResult<DentistResponse>> UpdateDentistAsync(Guid customerId, Guid dentistId, UpdateDentistRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var dentist = await db.Set<Dentist>().SingleOrDefaultAsync(row => row.Id == dentistId && row.CustomerId == customerId, cancellationToken);
        if (dentist is null)
        {
            return AdministrationResult.NotFound<DentistResponse>();
        }

        db.Entry(dentist).Property(row => row.Version).OriginalValue = request.Version;

        var changes = new Dictionary<string, object?>();
        void Flag(string field, string? current, string? updated, Action<string?> assign)
        {
            if (current != updated)
            {
                changes[field + "Changed"] = true;
                assign(updated);
            }
        }

        Flag("fullName", dentist.FullName, request.FullName.Trim(), value => dentist.FullName = value!);
        Flag("phone", dentist.Phone, Clean(request.Phone), value => dentist.Phone = value);
        Flag("email", dentist.Email, Clean(request.Email), value => dentist.Email = value);
        if (dentist.IsActive != request.IsActive)
        {
            changes["isActive"] = AuditLog.Change(dentist.IsActive, request.IsActive);
            dentist.IsActive = request.IsActive;
        }

        db.Entry(dentist).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            changes["customerId"] = customerId;
            audit.Add(AuditActions.DentistUpdated, AuditEntityTypes.Dentist, dentistId.ToString(), changes);
        }

        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetDentistAsync(customerId, dentistId, cancellationToken);
    }

    /// <summary>Deletes a contact nothing refers to yet; otherwise 409 <c>dentist_has_history</c> (deactivate it instead).</summary>
    public async Task<AdministrationResult<Done>> DeleteDentistAsync(Guid customerId, Guid dentistId, CancellationToken cancellationToken)
    {
        var dentist = await db.Set<Dentist>().SingleOrDefaultAsync(row => row.Id == dentistId && row.CustomerId == customerId, cancellationToken);
        if (dentist is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        audit.Add(AuditActions.DentistDeleted, AuditEntityTypes.Dentist, dentistId.ToString(), new Dictionary<string, object?> { ["customerId"] = customerId });
        db.Remove(dentist);

        return await TryDeleteAsync(CustomerErrorCodes.DentistHasHistory, cancellationToken);
    }

    // ---- Use on new documents (for the order, quotation and invoice modules) -----------------------

    /// <summary>Whether the customer exists, active or not (for modules that keep data per customer, such as customer prices).</summary>
    public Task<bool> ExistsAsync(Guid customerId, CancellationToken cancellationToken) =>
        db.Set<Customer>().AnyAsync(customer => customer.Id == customerId, cancellationToken);

    /// <summary>
    /// Checks that a customer (and optionally one of its dentist contacts) may be used on a new
    /// document: the customer exists and is active; the dentist belongs to that customer and is active.
    /// Existing documents are never affected by a later deactivation.
    /// </summary>
    /// <remarks>
    /// The rows are read <c>FOR SHARE</c> (customer first, then dentist): inside the caller's document
    /// transaction a concurrent deactivation or deletion waits until the document is committed.
    /// </remarks>
    /// <returns>
    /// 400 <c>validation_failed</c> on <c>customerId</c>/<c>dentistId</c> for an unknown customer or a
    /// dentist of another customer; 409 <c>customer_inactive</c> or <c>dentist_inactive</c>.
    /// </returns>
    public async Task<AdministrationResult<Done>> CheckUsableForNewDocumentAsync(Guid customerId, Guid? dentistId, CancellationToken cancellationToken)
    {
        var customer = await db.Database.SqlQuery<LockedActiveRow>(
            $"""SELECT "Id", "IsActive" FROM customers.customers WHERE "Id" = {customerId} FOR SHARE""").ToListAsync(cancellationToken);
        if (customer.Count == 0)
        {
            return AdministrationResult.Invalid<Done>("customerId", "The customer does not exist.");
        }

        if (!customer[0].IsActive)
        {
            return AdministrationResult.Conflict<Done>(CustomerErrorCodes.CustomerInactive);
        }

        return dentistId is { } id ? await CheckDentistUsableAsync(customerId, id, cancellationToken) : AdministrationResult.Ok(default(Done));
    }

    /// <summary>
    /// Checks that a dentist contact may be newly set on a document of the customer (also on an existing
    /// document): it belongs to the customer and is active. The row is read <c>FOR SHARE</c>.
    /// </summary>
    /// <returns>400 on <c>dentistId</c> for a dentist of another customer or an unknown one; 409 <c>dentist_inactive</c>.</returns>
    public async Task<AdministrationResult<Done>> CheckDentistUsableAsync(Guid customerId, Guid dentistId, CancellationToken cancellationToken)
    {
        var dentist = await db.Database.SqlQuery<LockedActiveRow>(
            $"""SELECT "Id", "IsActive" FROM customers.dentists WHERE "Id" = {dentistId} AND "CustomerId" = {customerId} FOR SHARE""").ToListAsync(cancellationToken);
        if (dentist.Count == 0)
        {
            return AdministrationResult.Invalid<Done>("dentistId", "The dentist does not belong to the customer.");
        }

        return dentist[0].IsActive ? AdministrationResult.Ok(default(Done)) : AdministrationResult.Conflict<Done>(CustomerErrorCodes.DentistInactive);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private async Task<AdministrationResult<CustomerResponse>> ReloadAsync(Guid id, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        return await GetAsync(id, cancellationToken);
    }

    private Task<bool> BusinessIdentifierTakenAsync(string? businessIdentifier, Guid? exceptId, CancellationToken cancellationToken) =>
        businessIdentifier is null
            ? Task.FromResult(false)
            : db.Set<Customer>().AnyAsync(customer => customer.BusinessIdentifier == businessIdentifier && customer.Id != exceptId, cancellationToken);

    /// <summary>Saves; false when a concurrent request took the same business identifier (unique index).</summary>
    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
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

    /// <summary>Saves a deletion; a foreign-key violation means other records refer to the row (its history).</summary>
    private async Task<AdministrationResult<Done>> TryDeleteAsync(string historyCode, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return AdministrationResult.Ok(default(Done));
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            db.ChangeTracker.Clear();
            return AdministrationResult.Conflict<Done>(historyCode);
        }
    }

    private static CustomerResponse ToResponse(Customer customer) => new(
        customer.Id,
        customer.Name,
        customer.BusinessIdentifier,
        customer.Phone,
        customer.Email,
        customer.Address,
        customer.DefaultCurrency,
        customer.IsActive,
        [.. customer.Dentists.Select(ToResponse)],
        customer.Version);

    private static DentistResponse ToResponse(Dentist dentist) =>
        new(dentist.Id, dentist.CustomerId, dentist.FullName, dentist.Phone, dentist.Email, dentist.IsActive, dentist.Version);

    private static string EscapeLike(string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
