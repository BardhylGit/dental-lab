using DentalLab.Application.Audit;
using DentalLab.Application.Catalog;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Domain.Catalog;
using DentalLab.Domain.Common;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Infrastructure.Catalog;

/// <summary>
/// Customer-specific product prices (T13): current pricing configuration per customer, product and
/// currency, separate from customer records, catalog data and standard prices. Every change is saved
/// with its audit entry by one <c>SaveChanges</c>. Concurrency: the unique index decides between two
/// concurrent creations (409 <c>customer_price_exists</c>); changes and removals carry the row's
/// <c>xmin</c> version (409 <c>concurrency_conflict</c>, raised by EF Core and mapped by the API).
/// </summary>
/// <remarks>
/// Amounts are returned only when the caller may see them (<c>includePrices</c>, decided by the API from
/// <c>Prices.View</c>). Inactive customers and products may keep and change their prices: the lifecycle
/// rules restrict only their use on new documents.
/// </remarks>
public sealed class CustomerPriceService(DentalLabDbContext db, AuditLog audit, CustomerService customers)
{
    /// <summary>The customer's prices ordered by product name, code and currency, filtered and paged; 404 for an unknown customer.</summary>
    public async Task<AdministrationResult<PagedResult<CustomerPriceResponse>>> ListAsync(
        Guid customerId, PageRequest paging, CustomerPriceListFilter filter, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        if (!await customers.ExistsAsync(customerId, cancellationToken))
        {
            return AdministrationResult.NotFound<PagedResult<CustomerPriceResponse>>();
        }

        var query = db.Set<CustomerProductPrice>().AsNoTracking().Where(price => price.CustomerId == customerId);
        if (filter.Currency is { } currency)
        {
            query = query.Where(price => price.Currency == currency);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + CatalogService.EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(price => EF.Functions.ILike(price.Product!.Code, pattern, @"\") || EF.Functions.ILike(price.Product!.Name, pattern, @"\"));
        }

        var total = await query.CountAsync(cancellationToken);
        var page = await Project(query
                .OrderBy(price => price.Product!.Name)
                .ThenBy(price => price.Product!.Code)
                .ThenBy(price => price.Currency)
                .Skip(paging.Skip)
                .Take(paging.PageSize))
            .ToListAsync(cancellationToken);

        return AdministrationResult.Ok(new PagedResult<CustomerPriceResponse>([.. page.Select(row => ToResponse(row, includePrices))], paging.Page, paging.PageSize, total));
    }

    public async Task<AdministrationResult<CustomerPriceResponse>> GetAsync(Guid customerId, Guid id, bool includePrices, CancellationToken cancellationToken)
    {
        var row = await Project(db.Set<CustomerProductPrice>().AsNoTracking().Where(price => price.Id == id && price.CustomerId == customerId))
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? AdministrationResult.NotFound<CustomerPriceResponse>() : AdministrationResult.Ok(ToResponse(row, includePrices));
    }

    /// <summary>
    /// Adds the customer's price for a product in one currency. 404 for an unknown customer, 400 on
    /// <c>productId</c> for an unknown product, 409 <c>customer_price_exists</c> when one is already set
    /// (also when a concurrent request set it first).
    /// </summary>
    public async Task<AdministrationResult<CustomerPriceResponse>> CreateAsync(Guid customerId, CreateCustomerPriceRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await customers.ExistsAsync(customerId, cancellationToken))
        {
            return AdministrationResult.NotFound<CustomerPriceResponse>();
        }

        var productCode = await db.Set<Product>().Where(product => product.Id == request.ProductId).Select(product => product.Code).SingleOrDefaultAsync(cancellationToken);
        if (productCode is null)
        {
            return AdministrationResult.Invalid<CustomerPriceResponse>("productId", "The product does not exist.");
        }

        if (await db.Set<CustomerProductPrice>().AnyAsync(
                price => price.CustomerId == customerId && price.ProductId == request.ProductId && price.Currency == request.Currency, cancellationToken))
        {
            return AdministrationResult.Conflict<CustomerPriceResponse>(PricingErrorCodes.CustomerPriceExists);
        }

        var price = new CustomerProductPrice
        {
            Id = Guid.NewGuid(),
            CustomerId = customerId,
            ProductId = request.ProductId,
            Currency = request.Currency,
            Amount = request.Amount,
        };
        db.Add(price);
        audit.Add(AuditActions.CustomerPriceCreated, AuditEntityTypes.CustomerPrice, price.Id.ToString(), Changes(price, productCode, request.Amount));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return AdministrationResult.Conflict<CustomerPriceResponse>(PricingErrorCodes.CustomerPriceExists);
        }

        db.ChangeTracker.Clear();
        return await GetAsync(customerId, price.Id, includePrices, cancellationToken);
    }

    /// <summary>Changes the amount (in the price's own currency). 409 <c>concurrency_conflict</c> for a stale <c>version</c>.</summary>
    public async Task<AdministrationResult<CustomerPriceResponse>> UpdateAsync(Guid customerId, Guid id, UpdateCustomerPriceRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var price = await db.Set<CustomerProductPrice>().Include(row => row.Product).SingleOrDefaultAsync(row => row.Id == id && row.CustomerId == customerId, cancellationToken);
        if (price is null)
        {
            return AdministrationResult.NotFound<CustomerPriceResponse>();
        }

        if (!Currencies.IsValidAmount(price.Currency, request.Amount))
        {
            return AdministrationResult.Invalid<CustomerPriceResponse>("amount", PricingMessages.Amount);
        }

        db.Entry(price).Property(row => row.Version).OriginalValue = request.Version;
        if (price.Amount != request.Amount)
        {
            audit.Add(AuditActions.CustomerPriceUpdated, AuditEntityTypes.CustomerPrice, id.ToString(), Changes(price, price.Product!.Code, AuditLog.Change(price.Amount, request.Amount)));
            price.Amount = request.Amount;
        }

        // Written even when unchanged, so a stale version is always a conflict.
        db.Entry(price).State = EntityState.Modified;
        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(customerId, id, includePrices, cancellationToken);
    }

    /// <summary>Removes the customer's price: the standard price in that currency applies again. Documents keep their snapshots.</summary>
    public async Task<AdministrationResult<Done>> DeleteAsync(Guid customerId, Guid id, CancellationToken cancellationToken)
    {
        var price = await db.Set<CustomerProductPrice>().Include(row => row.Product).SingleOrDefaultAsync(row => row.Id == id && row.CustomerId == customerId, cancellationToken);
        if (price is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        audit.Add(AuditActions.CustomerPriceDeleted, AuditEntityTypes.CustomerPrice, id.ToString(), Changes(price, price.Product!.Code, price.Amount));
        db.Remove(price);
        await db.SaveChangesAsync(cancellationToken);
        return AdministrationResult.Ok(default(Done));
    }

    /// <summary>
    /// Audit changes: identifying fields (visible to every <c>Audit.View</c> holder) and the amount
    /// (hidden without <c>Prices.View</c> by <see cref="AuditValueProtection"/>).
    /// </summary>
    private static Dictionary<string, object?> Changes(CustomerProductPrice price, string productCode, object? amount) => new()
    {
        ["customerId"] = price.CustomerId,
        ["productId"] = price.ProductId,
        ["productCode"] = productCode,
        ["currency"] = price.Currency,
        ["amount"] = amount,
    };

    private IQueryable<PriceRow> Project(IQueryable<CustomerProductPrice> query) =>
        query.Select(price => new PriceRow(
            price.Id,
            price.CustomerId,
            price.ProductId,
            price.Product!.Code,
            price.Product.Name,
            price.Product.IsActive,
            price.Currency,
            price.Amount,
            db.Set<ProductPrice>().Where(standard => standard.ProductId == price.ProductId && standard.Currency == price.Currency)
                .Select(standard => (decimal?)standard.Amount).FirstOrDefault(),
            price.Version));

    private static CustomerPriceResponse ToResponse(PriceRow row, bool includePrices) => new(
        row.Id,
        row.CustomerId,
        row.ProductId,
        row.ProductCode,
        row.ProductName,
        row.ProductIsActive,
        row.Currency,
        includePrices
            ? new CustomerPriceAmounts(Currencies.AtScale(row.Currency, row.Amount), row.StandardAmount is { } standard ? Currencies.AtScale(row.Currency, standard) : null)
            : null,
        row.Version);

    private sealed record PriceRow(
        Guid Id, Guid CustomerId, Guid ProductId, string ProductCode, string ProductName, bool ProductIsActive,
        string Currency, decimal Amount, decimal? StandardAmount, uint Version);
}

/// <summary>
/// Price resolution for new document lines (T13; for orders, quotations and invoices). For a customer,
/// product and the document's currency: the customer price, otherwise the standard price, otherwise an
/// explicit missing price. Never zero for a missing price, never another currency, never the
/// customer's default currency instead of the document's. Quantities, totals and rounding are the
/// document's concern. No caching: it reads the current configuration through the shared
/// <see cref="DentalLabDbContext"/>, so it runs inside the caller's document transaction.
/// </summary>
public sealed class PriceResolver(DentalLabDbContext db)
{
    /// <summary>
    /// Resolves the prices of several products in one query. Unknown products are absent from the result
    /// (callers validate products with <see cref="CatalogService.CheckUsableForNewDocumentAsync"/>).
    /// </summary>
    /// <exception cref="ArgumentException">For a currency other than ALL or EUR.</exception>
    public async Task<IReadOnlyDictionary<Guid, ResolvedPrice>> ResolveAsync(Guid customerId, string currency, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (!Currencies.IsSupported(currency))
        {
            throw new ArgumentException($"Unsupported currency '{currency}'.", nameof(currency));
        }

        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, ResolvedPrice>();
        }

        var rows = await db.Set<Product>().AsNoTracking()
            .Where(product => ids.Contains(product.Id))
            .Select(product => new
            {
                product.Id,
                Standard = product.Prices.Where(price => price.Currency == currency).Select(price => (decimal?)price.Amount).FirstOrDefault(),
                Customer = db.Set<CustomerProductPrice>()
                    .Where(price => price.CustomerId == customerId && price.ProductId == product.Id && price.Currency == currency)
                    .Select(price => (decimal?)price.Amount).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(
            row => row.Id,
            row => new ResolvedPrice(row.Id, currency, AtScale(currency, row.Standard), AtScale(currency, row.Customer)));
    }

    /// <summary>Resolves one product's price; null for an unknown product.</summary>
    public async Task<ResolvedPrice?> ResolveAsync(Guid customerId, string currency, Guid productId, CancellationToken cancellationToken) =>
        (await ResolveAsync(customerId, currency, [productId], cancellationToken)).GetValueOrDefault(productId);

    /// <summary>
    /// The price snapshot of a document line: the resolved price, or a manual price when one is given.
    /// A manual price needs <c>Prices.Override</c> (<paramref name="canOverride"/>, from the caller's current
    /// permissions) and must follow the currency scale.
    /// </summary>
    /// <returns>
    /// 403 <c>price_override_forbidden</c> for a manual price without permission; 400 on
    /// <paramref name="field"/> for a manual price outside the currency scale; 409 <c>price_missing</c>
    /// when there is no price in the currency and no manual price.
    /// </returns>
    public static AdministrationResult<PriceSnapshot> Finalize(ResolvedPrice price, decimal? manualPrice, bool canOverride, string field = "unitPrice")
    {
        ArgumentNullException.ThrowIfNull(price);

        if (manualPrice is { } manual)
        {
            if (!canOverride)
            {
                return AdministrationResult.Fail<PriceSnapshot>(new AdministrationError(AdministrationFailure.Forbidden, PricingErrorCodes.PriceOverrideForbidden));
            }

            if (!Currencies.IsValidAmount(price.Currency, manual))
            {
                return AdministrationResult.Invalid<PriceSnapshot>(field, PricingMessages.Amount);
            }
        }

        return PriceSnapshot.For(price, manualPrice) is { } snapshot
            ? AdministrationResult.Ok(snapshot)
            : AdministrationResult.Conflict<PriceSnapshot>(PricingErrorCodes.PriceMissing);
    }

    private static decimal? AtScale(string currency, decimal? amount) => amount is { } value ? Currencies.AtScale(currency, value) : null;
}
