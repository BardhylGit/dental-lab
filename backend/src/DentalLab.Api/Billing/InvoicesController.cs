using DentalLab.Api.ErrorHandling;
using DentalLab.Api.Identity;
using DentalLab.Api.Orders;
using DentalLab.Application.Billing;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Billing;
using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Billing;

/// <summary>
/// Invoices (T23). Reading needs <c>Invoices.View</c>; amounts appear only with <c>Prices.View</c>.
/// Creating, editing and issuing drafts need <c>Invoices.Create</c> and <c>Prices.View</c> (a financial
/// document; only the details edit works without it); selecting orders (creation from orders, replacing
/// the orders, the eligible-order list) also needs <c>Orders.View</c>. Issuing needs an
/// <c>Idempotency-Key</c> header (a UUID). Manual unit prices on direct lines need <c>Prices.Override</c>.
/// Invoices are never deleted. Cancellation and the PDF download: T24.
/// </summary>
[ApiController]
[Route("api/invoices")]
public sealed class InvoicesController(InvoiceService invoices, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>
    /// Invoices, newest first, filtered server-side (<c>search</c> on number or customer name, <c>customerId</c>,
    /// <c>status</c>, <c>currency</c>, <c>kind</c>, <c>orderId</c>, inclusive <c>issueDateFrom</c>/<c>issueDateTo</c>) and paged.
    /// </summary>
    [HttpGet]
    [RequirePermission(Permissions.InvoicesView)]
    public async Task<ActionResult<PagedResult<InvoiceSummaryResponse>>> List([FromQuery] PageRequest paging, [FromQuery] InvoiceListFilter filter, CancellationToken cancellationToken) =>
        Ok(await invoices.ListAsync(paging, filter, Caller().CanSeePrices, cancellationToken));

    /// <summary>
    /// Orders that can be invoiced now (<c>Ready</c>/<c>Delivered</c>, not on an active issued invoice),
    /// filtered by <c>customerId</c>, <c>currency</c> and <c>search</c> (order number), oldest first, paged.
    /// Needs <c>Invoices.Create</c> and <c>Orders.View</c>; totals only with <c>Prices.View</c>. Advisory:
    /// issuance checks the orders again.
    /// </summary>
    [HttpGet("eligible-orders")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<PagedResult<EligibleOrderResponse>>> EligibleOrders([FromQuery] PageRequest paging, [FromQuery] EligibleOrderFilter filter, CancellationToken cancellationToken) =>
        CurrentAccess().HasPermission(Permissions.OrdersView)
            ? Ok(await invoices.ListEligibleOrdersAsync(paging, filter, Caller().CanSeePrices, cancellationToken))
            : ForbiddenProblem();

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.InvoicesView)]
    public async Task<ActionResult<InvoiceResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await invoices.GetAsync(id, Caller().CanSeePrices, cancellationToken));

    /// <summary>Creates a direct draft invoice (no order), priced by the server.</summary>
    [HttpPost]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> Create(CreateInvoiceRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices ? Created(await invoices.CreateAsync(request, caller, cancellationToken)) : ForbiddenProblem();
    }

    /// <summary>Creates a draft invoice of whole orders (one: individual; several: consolidated), copying their snapshots.</summary>
    [HttpPost("from-orders")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> CreateFromOrders(CreateInvoiceFromOrdersRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices && CurrentAccess().HasPermission(Permissions.OrdersView)
            ? Created(await invoices.CreateFromOrdersAsync(request, caller, cancellationToken))
            : ForbiddenProblem();
    }

    /// <summary>Replaces the details of a draft (notes; dentist and patient reference on direct invoices).</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> Update(Guid id, UpdateInvoiceRequest request, CancellationToken cancellationToken) =>
        Result(await invoices.UpdateAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>Replaces the lines of a direct draft; existing lines keep their price snapshot, new lines are priced now.</summary>
    [HttpPut("{id:guid}/items")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> ReplaceItems(Guid id, ReplaceInvoiceItemsRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices ? Result(await invoices.ReplaceItemsAsync(id, request, caller, cancellationToken)) : ForbiddenProblem();
    }

    /// <summary>Replaces the orders of an order draft; every listed order is copied again from its current state.</summary>
    [HttpPut("{id:guid}/orders")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> ReplaceOrders(Guid id, ReplaceInvoiceOrdersRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices && CurrentAccess().HasPermission(Permissions.OrdersView)
            ? Result(await invoices.ReplaceOrdersAsync(id, request, caller, cancellationToken))
            : ForbiddenProblem();
    }

    /// <summary>
    /// Issues a draft: order revalidation and links, number <c>INV-YYYY-NNNNN</c>, issue date, PDF snapshot
    /// and audit in one transaction. A retry with the same <c>Idempotency-Key</c> returns the issued
    /// invoice; the key with another request is 409 <c>idempotency_key_reused</c>.
    /// </summary>
    [HttpPost("{id:guid}/issue")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> Issue(
        Guid id, [FromHeader(Name = OrdersController.IdempotencyKeyHeader)] string? idempotencyKey, IssueInvoiceRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        if (!caller.CanSeePrices)
        {
            return ForbiddenProblem();
        }

        if (!Guid.TryParse(idempotencyKey, out var key) || key == Guid.Empty)
        {
            return AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(
                AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, OrdersController.IdempotencyKeyHeader, "A UUID Idempotency-Key header is required."));
        }

        return Result(await invoices.IssueAsync(id, key, request, caller, cancellationToken));
    }

    private UserAccess CurrentAccess() =>
        CurrentUserAccess.Get(HttpContext) ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");

    /// <summary>The caller's current permissions (read from the database on this request).</summary>
    private InvoiceCaller Caller()
    {
        var access = CurrentAccess();
        return new InvoiceCaller(access.UserId, access.HasPermission(Permissions.PricesView), access.HasPermission(Permissions.PricesOverride));
    }

    private ObjectResult ForbiddenProblem() =>
        AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(AdministrationFailure.Forbidden, "forbidden"));

    private ActionResult<InvoiceResponse> Created(AdministrationResult<InvoiceResponse> result) =>
        result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

public static class BillingConfiguration
{
    public static IServiceCollection AddDentalLabBilling(this IServiceCollection services)
    {
        services.AddScoped<InvoiceOrderLinks>();
        services.AddScoped<InvoiceService>();
        return services;
    }
}
