using DentalLab.Api.Identity;
using DentalLab.Application.Catalog;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Catalog;

/// <summary>Product categories (T12). Reading requires <c>Products.View</c>, changes <c>Products.Manage</c>. Every change is audited.</summary>
[ApiController]
[Route("api/product-categories")]
public sealed class ProductCategoriesController(CatalogService catalog, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>All categories ordered by name, with their number of products.</summary>
    [HttpGet]
    [RequirePermission(Permissions.ProductsView)]
    public async Task<ActionResult<IReadOnlyList<ProductCategoryResponse>>> List(CancellationToken cancellationToken) =>
        Ok(await catalog.ListCategoriesAsync(cancellationToken));

    /// <summary>409 <c>category_name_taken</c> when another category has the name (ignoring case).</summary>
    [HttpPost]
    [RequirePermission(Permissions.ProductsManage)]
    public async Task<ActionResult<ProductCategoryResponse>> Create(CreateProductCategoryRequest request, CancellationToken cancellationToken)
    {
        var result = await catalog.CreateCategoryAsync(request, cancellationToken);
        return result.Succeeded
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Renames the category. 409 <c>concurrency_conflict</c> for a stale <c>version</c>.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.ProductsManage)]
    public async Task<ActionResult<ProductCategoryResponse>> Update(Guid id, UpdateProductCategoryRequest request, CancellationToken cancellationToken)
    {
        var result = await catalog.UpdateCategoryAsync(id, request, cancellationToken);
        return result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Deletes a category without products; 409 <c>category_in_use</c> otherwise.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await catalog.DeleteCategoryAsync(id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }
}

/// <summary>
/// Products and services with their standard prices (T12). Catalog data requires <c>Products.View</c>
/// to read and <c>Products.Manage</c> to change. Standard prices are a separate concern: they appear in
/// responses only for callers with <c>Prices.View</c>, and only <c>Prices.Manage</c> changes them.
/// </summary>
[ApiController]
[Route("api/products")]
public sealed class ProductsController(CatalogService catalog, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>Products ordered by name, filtered server-side (<c>search</c>, <c>categoryId</c>, <c>isActive</c>) and paged.</summary>
    [HttpGet]
    [RequirePermission(Permissions.ProductsView)]
    public async Task<ActionResult<PagedResult<ProductResponse>>> List([FromQuery] PageRequest paging, [FromQuery] ProductListFilter filter, CancellationToken cancellationToken) =>
        Ok(await catalog.ListAsync(paging, filter, CanSeePrices(), cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.ProductsView)]
    public async Task<ActionResult<ProductResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await catalog.GetAsync(id, CanSeePrices(), cancellationToken));

    /// <summary>Creates an active product without prices. 409 <c>product_code_taken</c> for a code in use.</summary>
    [HttpPost]
    [RequirePermission(Permissions.ProductsManage)]
    public async Task<ActionResult<ProductResponse>> Create(CreateProductRequest request, CancellationToken cancellationToken)
    {
        var result = await catalog.CreateAsync(request, CanSeePrices(), cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Replaces the catalog data, including <c>isActive</c> (an inactive product can't be used on new
    /// documents; history is kept). 409 <c>concurrency_conflict</c> or <c>product_code_taken</c>.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.ProductsManage)]
    public async Task<ActionResult<ProductResponse>> Update(Guid id, UpdateProductRequest request, CancellationToken cancellationToken) =>
        Result(await catalog.UpdateAsync(id, request, CanSeePrices(), cancellationToken));

    /// <summary>Deletes a product without history; 409 <c>product_has_history</c> otherwise (deactivate it instead).</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.ProductsManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await catalog.DeleteAsync(id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Replaces the standard ALL and EUR prices (null removes one). Amounts follow the currency scale
    /// (ALL whole, EUR 2 decimals) and are never negative. 409 <c>concurrency_conflict</c> for a stale
    /// product <c>version</c>.
    /// </summary>
    [HttpPut("{id:guid}/prices")]
    [RequirePermission(Permissions.PricesManage)]
    public async Task<ActionResult<ProductResponse>> UpdatePrices(Guid id, UpdateStandardPricesRequest request, CancellationToken cancellationToken) =>
        Result(await catalog.UpdatePricesAsync(id, request, CanSeePrices(), cancellationToken));

    /// <summary>Prices are shown only with <c>Prices.View</c> (read from the database on this request).</summary>
    private bool CanSeePrices() => CurrentUserAccess.Get(HttpContext)?.HasPermission(Permissions.PricesView) == true;

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

/// <summary>
/// A customer's own product prices (T13), under the customer: every action needs <c>Customers.View</c>.
/// Reading needs <c>Prices.View</c> as well (the resource is prices); changes need
/// <c>Prices.ManageCustomerPrices</c>, and their responses carry amounts only with <c>Prices.View</c>.
/// </summary>
[ApiController]
[Route("api/customers/{customerId:guid}/prices")]
[RequirePermission(Permissions.CustomersView)]
public sealed class CustomerPricesController(CustomerPriceService prices, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>The customer's prices ordered by product, filtered server-side (<c>search</c> on product code or name, <c>currency</c>) and paged.</summary>
    [HttpGet]
    [RequirePermission(Permissions.PricesView)]
    public async Task<ActionResult<PagedResult<CustomerPriceResponse>>> List(Guid customerId, [FromQuery] PageRequest paging, [FromQuery] CustomerPriceListFilter filter, CancellationToken cancellationToken) =>
        Result(await prices.ListAsync(customerId, paging, filter, includePrices: true, cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.PricesView)]
    public async Task<ActionResult<CustomerPriceResponse>> Get(Guid customerId, Guid id, CancellationToken cancellationToken) =>
        Result(await prices.GetAsync(customerId, id, includePrices: true, cancellationToken));

    /// <summary>Sets the customer's price for a product in one currency. 409 <c>customer_price_exists</c> when one is already set.</summary>
    [HttpPost]
    [RequirePermission(Permissions.PricesManageCustomerPrices)]
    public async Task<ActionResult<CustomerPriceResponse>> Create(Guid customerId, CreateCustomerPriceRequest request, CancellationToken cancellationToken)
    {
        var result = await prices.CreateAsync(customerId, request, CanSeePrices(), cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { customerId, id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Changes the amount (price's own currency and scale). 409 <c>concurrency_conflict</c> for a stale <c>version</c>.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.PricesManageCustomerPrices)]
    public async Task<ActionResult<CustomerPriceResponse>> Update(Guid customerId, Guid id, UpdateCustomerPriceRequest request, CancellationToken cancellationToken) =>
        Result(await prices.UpdateAsync(customerId, id, request, CanSeePrices(), cancellationToken));

    /// <summary>Removes the customer's price; the standard price in that currency applies again.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.PricesManageCustomerPrices)]
    public async Task<IActionResult> Delete(Guid customerId, Guid id, CancellationToken cancellationToken)
    {
        var result = await prices.DeleteAsync(customerId, id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    private bool CanSeePrices() => CurrentUserAccess.Get(HttpContext)?.HasPermission(Permissions.PricesView) == true;

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

public static class CatalogConfiguration
{
    public static IServiceCollection AddDentalLabCatalog(this IServiceCollection services)
    {
        services.AddScoped<CatalogService>();
        services.AddScoped<CustomerPriceService>();
        services.AddScoped<PriceResolver>();
        return services;
    }
}
