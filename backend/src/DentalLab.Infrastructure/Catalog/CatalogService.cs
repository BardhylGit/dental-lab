using DentalLab.Application.Audit;
using DentalLab.Application.Catalog;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Domain.Common;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Infrastructure.Catalog;

/// <summary>
/// The product catalog and its standard prices (T12). Every change is saved by one
/// <c>SaveChanges</c> together with its audit entry. A stale <c>version</c> is a 409
/// <c>concurrency_conflict</c> (raised by EF Core and mapped by the API).
/// </summary>
/// <remarks>
/// Prices are returned only when the caller may see them (<c>includePrices</c>, decided by the API from
/// <c>Prices.View</c>). Catalog data (code, name, unit, category) is business data and is audited with
/// old and new values; so are standard prices (ADR 0003).
/// </remarks>
public sealed class CatalogService(DentalLabDbContext db, AuditLog audit)
{
    // ---- Categories -------------------------------------------------------------------------------

    public async Task<IReadOnlyList<ProductCategoryResponse>> ListCategoriesAsync(CancellationToken cancellationToken) =>
        await db.Set<ProductCategory>().AsNoTracking()
            .OrderBy(category => category.Name)
            .ThenBy(category => category.Id)
            .Select(category => new ProductCategoryResponse(
                category.Id,
                category.Name,
                db.Set<Product>().Count(product => product.CategoryId == category.Id),
                category.Version))
            .ToListAsync(cancellationToken);

    public async Task<AdministrationResult<ProductCategoryResponse>> CreateCategoryAsync(CreateProductCategoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var category = new ProductCategory { Id = Guid.NewGuid(), Name = request.Name.Trim(), NormalizedName = CatalogFormats.NormalizeName(request.Name) };
        if (await db.Set<ProductCategory>().AnyAsync(row => row.NormalizedName == category.NormalizedName, cancellationToken))
        {
            return AdministrationResult.Conflict<ProductCategoryResponse>(CatalogErrorCodes.CategoryNameTaken);
        }

        db.Add(category);
        audit.Add(AuditActions.ProductCategoryCreated, AuditEntityTypes.ProductCategory, category.Id.ToString(), new Dictionary<string, object?> { ["name"] = category.Name });
        if (!await TrySaveAsync(cancellationToken))
        {
            return AdministrationResult.Conflict<ProductCategoryResponse>(CatalogErrorCodes.CategoryNameTaken);
        }

        return await CategoryAsync(category.Id, cancellationToken);
    }

    public async Task<AdministrationResult<ProductCategoryResponse>> UpdateCategoryAsync(Guid id, UpdateProductCategoryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var category = await db.Set<ProductCategory>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (category is null)
        {
            return AdministrationResult.NotFound<ProductCategoryResponse>();
        }

        db.Entry(category).Property(row => row.Version).OriginalValue = request.Version;
        var name = request.Name.Trim();
        var normalized = CatalogFormats.NormalizeName(name);
        if (normalized != category.NormalizedName
            && await db.Set<ProductCategory>().AnyAsync(row => row.NormalizedName == normalized && row.Id != id, cancellationToken))
        {
            return AdministrationResult.Conflict<ProductCategoryResponse>(CatalogErrorCodes.CategoryNameTaken);
        }

        if (name != category.Name)
        {
            audit.Add(AuditActions.ProductCategoryUpdated, AuditEntityTypes.ProductCategory, id.ToString(), new Dictionary<string, object?> { ["name"] = AuditLog.Change(category.Name, name) });
            category.Name = name;
            category.NormalizedName = normalized;
        }

        db.Entry(category).State = EntityState.Modified;
        if (!await TrySaveAsync(cancellationToken))
        {
            return AdministrationResult.Conflict<ProductCategoryResponse>(CatalogErrorCodes.CategoryNameTaken);
        }

        return await CategoryAsync(id, cancellationToken);
    }

    /// <summary>Deletes a category without products; 409 <c>category_in_use</c> otherwise.</summary>
    public async Task<AdministrationResult<Done>> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken)
    {
        var category = await db.Set<ProductCategory>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (category is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        if (await db.Set<Product>().AnyAsync(product => product.CategoryId == id, cancellationToken))
        {
            return AdministrationResult.Conflict<Done>(CatalogErrorCodes.CategoryInUse);
        }

        audit.Add(AuditActions.ProductCategoryDeleted, AuditEntityTypes.ProductCategory, id.ToString(), new Dictionary<string, object?> { ["name"] = category.Name });
        db.Remove(category);
        return await TryDeleteAsync(CatalogErrorCodes.CategoryInUse, cancellationToken);
    }

    // ---- Products ---------------------------------------------------------------------------------

    public async Task<PagedResult<ProductResponse>> ListAsync(PageRequest paging, ProductListFilter filter, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Product>().AsNoTracking();
        if (filter.IsActive is { } isActive)
        {
            query = query.Where(product => product.IsActive == isActive);
        }

        if (filter.CategoryId is { } categoryId)
        {
            query = query.Where(product => product.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(product => EF.Functions.ILike(product.Code, pattern, @"\") || EF.Functions.ILike(product.Name, pattern, @"\"));
        }

        var total = await query.CountAsync(cancellationToken);
        var page = await query
            .Include(product => product.Category)
            .Include(product => product.Prices)
            .OrderBy(product => product.Name)
            .ThenBy(product => product.Code)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return new PagedResult<ProductResponse>([.. page.Select(product => ToResponse(product, includePrices))], paging.Page, paging.PageSize, total);
    }

    public async Task<AdministrationResult<ProductResponse>> GetAsync(Guid id, bool includePrices, CancellationToken cancellationToken)
    {
        var product = await db.Set<Product>().AsNoTracking()
            .Include(row => row.Category)
            .Include(row => row.Prices)
            .SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        return product is null ? AdministrationResult.NotFound<ProductResponse>() : AdministrationResult.Ok(ToResponse(product, includePrices));
    }

    public async Task<AdministrationResult<ProductResponse>> CreateAsync(CreateProductRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var product = new Product
        {
            Id = Guid.NewGuid(),
            Code = CatalogFormats.NormalizeCode(request.Code),
            Name = request.Name.Trim(),
            Unit = request.Unit.Trim(),
            CategoryId = request.CategoryId,
            IsActive = true,
        };

        var category = await CategoryNameAsync(request.CategoryId, cancellationToken);
        if (request.CategoryId is not null && category is null)
        {
            return AdministrationResult.Invalid<ProductResponse>("categoryId", "The category does not exist.");
        }

        if (await CodeTakenAsync(product.Code, null, cancellationToken))
        {
            return AdministrationResult.Conflict<ProductResponse>(CatalogErrorCodes.ProductCodeTaken);
        }

        db.Add(product);
        audit.Add(AuditActions.ProductCreated, AuditEntityTypes.Product, product.Id.ToString(), new Dictionary<string, object?>
        {
            ["code"] = product.Code,
            ["name"] = product.Name,
            ["unit"] = product.Unit,
            ["category"] = category,
            ["isActive"] = true,
        });
        if (!await TrySaveAsync(cancellationToken))
        {
            return AdministrationResult.Conflict<ProductResponse>(CatalogErrorCodes.ProductCodeTaken);
        }

        db.ChangeTracker.Clear();
        return await GetAsync(product.Id, includePrices, cancellationToken);
    }

    /// <summary>Replaces the catalog data, including activation. Prices are not touched.</summary>
    public async Task<AdministrationResult<ProductResponse>> UpdateAsync(Guid id, UpdateProductRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var product = await db.Set<Product>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (product is null)
        {
            return AdministrationResult.NotFound<ProductResponse>();
        }

        db.Entry(product).Property(row => row.Version).OriginalValue = request.Version;

        var category = await CategoryNameAsync(request.CategoryId, cancellationToken);
        if (request.CategoryId is not null && category is null)
        {
            return AdministrationResult.Invalid<ProductResponse>("categoryId", "The category does not exist.");
        }

        var code = CatalogFormats.NormalizeCode(request.Code);
        if (code != product.Code && await CodeTakenAsync(code, id, cancellationToken))
        {
            return AdministrationResult.Conflict<ProductResponse>(CatalogErrorCodes.ProductCodeTaken);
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

        Track("code", product.Code, code, value => product.Code = value);
        Track("name", product.Name, request.Name.Trim(), value => product.Name = value);
        Track("unit", product.Unit, request.Unit.Trim(), value => product.Unit = value);
        if (product.CategoryId != request.CategoryId)
        {
            changes["category"] = AuditLog.Change(await CategoryNameAsync(product.CategoryId, cancellationToken), category);
            product.CategoryId = request.CategoryId;
        }

        Track("isActive", product.IsActive, request.IsActive, value => product.IsActive = value);

        // Always written with the client's version as the expected xmin (a stale version is a 409 even
        // when nothing changed). Only real changes are audited.
        db.Entry(product).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            audit.Add(AuditActions.ProductUpdated, AuditEntityTypes.Product, id.ToString(), changes);
        }

        if (!await TrySaveAsync(cancellationToken))
        {
            return AdministrationResult.Conflict<ProductResponse>(CatalogErrorCodes.ProductCodeTaken);
        }

        db.ChangeTracker.Clear();
        return await GetAsync(id, includePrices, cancellationToken);
    }

    /// <summary>
    /// Deletes a product nothing refers to yet, with its standard prices. A product with history
    /// (orders or documents referencing it) is never deleted: 409 <c>product_has_history</c>;
    /// deactivate it instead.
    /// </summary>
    public async Task<AdministrationResult<Done>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var product = await db.Set<Product>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (product is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        audit.Add(AuditActions.ProductDeleted, AuditEntityTypes.Product, id.ToString(), new Dictionary<string, object?> { ["code"] = product.Code, ["name"] = product.Name });
        db.Remove(product);
        return await TryDeleteAsync(CatalogErrorCodes.ProductHasHistory, cancellationToken);
    }

    /// <summary>
    /// Replaces the product's standard prices: a value sets the price in that currency, null removes
    /// it (a removed price is "missing", never zero). The product row is written too, so the product's
    /// version guards both catalog data and prices. Existing document snapshots are never touched.
    /// </summary>
    public async Task<AdministrationResult<ProductResponse>> UpdatePricesAsync(Guid id, UpdateStandardPricesRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Lock the product row first: a concurrent price change then waits and fails the version check
        // (409) instead of colliding on the price rows' primary key.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"""SELECT 1 FROM catalog.products WHERE "Id" = {id} FOR UPDATE""", cancellationToken);

        var product = await db.Set<Product>().Include(row => row.Prices).SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (product is null)
        {
            return AdministrationResult.NotFound<ProductResponse>();
        }

        db.Entry(product).Property(row => row.Version).OriginalValue = request.Version;

        var changes = new Dictionary<string, object?>();
        foreach (var (currency, amount) in new[] { (Currencies.All, request.All), (Currencies.Eur, request.Eur) })
        {
            var price = product.Prices.SingleOrDefault(row => row.Currency == currency);
            if (price?.Amount == amount)
            {
                continue;
            }

            changes[currency] = AuditLog.Change(price?.Amount, amount);
            if (amount is null)
            {
                product.Prices.Remove(price!);
            }
            else if (price is null)
            {
                product.Prices.Add(new ProductPrice { ProductId = id, Currency = currency, Amount = amount.Value });
            }
            else
            {
                price.Amount = amount.Value;
            }
        }

        db.Entry(product).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            audit.Add(AuditActions.ProductPricesUpdated, AuditEntityTypes.Product, id.ToString(), changes);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(id, includePrices, cancellationToken);
    }

    // ---- Use on new documents (for the pricing, order, quotation and invoice modules) --------------

    /// <summary>
    /// Checks that a product may be used on a new document: it exists and is active. Existing documents
    /// keep their snapshots and are never affected by later catalog changes.
    /// </summary>
    /// <returns>400 <c>validation_failed</c> on <c>productId</c> for an unknown product; 409 <c>product_inactive</c>.</returns>
    public Task<AdministrationResult<Done>> CheckUsableForNewDocumentAsync(Guid productId, CancellationToken cancellationToken) =>
        CheckUsableForNewDocumentAsync([productId], _ => "productId", cancellationToken);

    /// <summary>
    /// Checks several products for new document lines in one query. The rows are read <c>FOR SHARE</c>
    /// in id order: inside the caller's document transaction a concurrent deactivation or deletion waits
    /// until the document is committed, and concurrent documents lock in the same order.
    /// </summary>
    /// <param name="productIds">The products of the new lines, in line order (duplicates allowed).</param>
    /// <param name="field">The validation field of the line at an index (for example <c>items[2].productId</c>).</param>
    /// <returns>The first problem in line order: 400 on that line's field for an unknown product; 409 <c>product_inactive</c>.</returns>
    public async Task<AdministrationResult<Done>> CheckUsableForNewDocumentAsync(IReadOnlyList<Guid> productIds, Func<int, string> field, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        ArgumentNullException.ThrowIfNull(field);
        if (productIds.Count == 0)
        {
            return AdministrationResult.Ok(default(Done));
        }

        var ids = productIds.Distinct().ToArray();
        var rows = await db.Database.SqlQuery<LockedActiveRow>(
            $"""SELECT "Id", "IsActive" FROM catalog.products WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR SHARE""").ToListAsync(cancellationToken);
        var active = rows.ToDictionary(row => row.Id, row => row.IsActive);

        for (var index = 0; index < productIds.Count; index++)
        {
            if (!active.TryGetValue(productIds[index], out var isActive))
            {
                return AdministrationResult.Invalid<Done>(field(index), "The product does not exist.");
            }

            if (!isActive)
            {
                return AdministrationResult.Conflict<Done>(CatalogErrorCodes.ProductInactive);
            }
        }

        return AdministrationResult.Ok(default(Done));
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private async Task<AdministrationResult<ProductCategoryResponse>> CategoryAsync(Guid id, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var category = (await ListCategoriesAsync(cancellationToken)).SingleOrDefault(row => row.Id == id);
        return category is null ? AdministrationResult.NotFound<ProductCategoryResponse>() : AdministrationResult.Ok(category);
    }

    private async Task<string?> CategoryNameAsync(Guid? categoryId, CancellationToken cancellationToken) =>
        categoryId is null
            ? null
            : await db.Set<ProductCategory>().Where(category => category.Id == categoryId).Select(category => category.Name).SingleOrDefaultAsync(cancellationToken);

    private Task<bool> CodeTakenAsync(string code, Guid? exceptId, CancellationToken cancellationToken) =>
        db.Set<Product>().AnyAsync(product => product.Code == code && product.Id != exceptId, cancellationToken);

    /// <summary>Saves; false when a concurrent request took the same unique value (code or category name).</summary>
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

    /// <summary>Saves a deletion; a foreign-key violation means other records refer to the row.</summary>
    private async Task<AdministrationResult<Done>> TryDeleteAsync(string referencedCode, CancellationToken cancellationToken)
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

    private static ProductResponse ToResponse(Product product, bool includePrices) => new(
        product.Id,
        product.Code,
        product.Name,
        product.Unit,
        product.Category is null ? null : new CategoryReference(product.Category.Id, product.Category.Name),
        product.IsActive,
        includePrices ? new StandardPrices(PriceIn(product, Currencies.All), PriceIn(product, Currencies.Eur)) : null,
        product.Version);

    /// <summary>The standard price in the currency at the currency's scale (ALL without decimals), or null when missing.</summary>
    private static decimal? PriceIn(Product product, string currency) =>
        product.Prices.SingleOrDefault(price => price.Currency == currency) is { } price
            ? decimal.Round(price.Amount, Currencies.Scale(currency), MidpointRounding.AwayFromZero)
            : null;

    internal static string EscapeLike(string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);
}
