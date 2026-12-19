using DentalLab.Api.Identity;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Application.Orders;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Orders;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Orders;

/// <summary>
/// Orders (T15). Reading needs <c>Orders.View</c>; amounts (line prices, totals) appear only for callers
/// with <c>Prices.View</c>. Creating needs <c>Orders.Create</c> and <c>Prices.View</c> (a financial
/// document) plus an <c>Idempotency-Key</c> header (a UUID); editing details needs <c>Orders.Edit</c>,
/// replacing lines <c>Orders.Edit</c> and <c>Prices.View</c>, and assignments <c>Orders.Assign</c>.
/// Manual unit prices need <c>Prices.Override</c>. Status changes (T16) need <c>Orders.UpdateStatus</c>,
/// cancelling <c>Orders.Cancel</c> and reopening <c>Orders.Reopen</c>, never <c>Prices.View</c> (amounts
/// are then left out of the response). Orders are never deleted.
/// </summary>
[ApiController]
[Route("api/orders")]
public sealed class OrdersController(OrderService orders, UserAdministrationService users, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>
    /// Order-entry price preview (T17): what new lines of the products would be priced at now for the
    /// customer in the currency (customer price → standard price → missing). Needs <c>Orders.Create</c> or
    /// <c>Orders.Edit</c> and <c>Prices.View</c>. Read-only; saving the order resolves the prices again.
    /// </summary>
    [HttpGet("price-preview")]
    [RequirePermission(Permissions.OrdersCreate, Permissions.OrdersEdit)]
    public async Task<ActionResult<IReadOnlyList<OrderPricePreviewItem>>> PricePreview([FromQuery] OrderPricePreviewQuery query, CancellationToken cancellationToken) =>
        Caller().CanSeePrices ? Ok(await orders.PreviewPricesAsync(query, cancellationToken)) : ForbiddenProblem();

    /// <summary>
    /// Active employees (with or without application access) for assigning work and filtering orders
    /// (T17): only id and full name, so <c>Users.Manage</c> isn't needed. Needs <c>Orders.View</c> or <c>Orders.Assign</c>.
    /// </summary>
    [HttpGet("assignable-users")]
    [RequirePermission(Permissions.OrdersView, Permissions.OrdersAssign)]
    public async Task<ActionResult<PagedResult<EmployeeReference>>> AssignableUsers([FromQuery] PageRequest paging, [FromQuery] AssignableUserFilter filter, CancellationToken cancellationToken) =>
        Ok(await users.ListAssignableAsync(paging, filter.Search, cancellationToken));

    /// <summary>
    /// Orders, newest first, filtered server-side (<c>search</c>, <c>customerId</c>, <c>status</c>, <c>assigneeId</c>,
    /// inclusive <c>dueDateFrom</c>/<c>dueDateTo</c>) and paged.
    /// </summary>
    [HttpGet]
    [RequirePermission(Permissions.OrdersView)]
    public async Task<ActionResult<PagedResult<OrderSummaryResponse>>> List([FromQuery] PageRequest paging, [FromQuery] OrderListFilter filter, CancellationToken cancellationToken) =>
        Ok(await orders.ListAsync(paging, filter, Caller().CanSeePrices, cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.OrdersView)]
    public async Task<ActionResult<OrderResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var access = CurrentUserAccess.Get(HttpContext);
        return Result(await orders.GetAsync(
            id,
            Caller().CanSeePrices,
            includeSourceQuotation: access?.HasPermission(Permissions.QuotationsView) == true,
            includeActiveInvoice: access?.HasPermission(Permissions.InvoicesView) == true,
            cancellationToken));
    }

    /// <summary>
    /// Creates a <c>Pending</c> order numbered <c>ORD-YYYY-NNNNN</c>, priced by the server. A retry with the
    /// same <c>Idempotency-Key</c> returns the order created first (201); the key with a different request
    /// is 409 <c>idempotency_key_reused</c>.
    /// </summary>
    [HttpPost]
    [RequirePermission(Permissions.OrdersCreate)]
    public async Task<ActionResult<OrderResponse>> Create(
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, CreateOrderRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        if (!caller.CanSeePrices)
        {
            return ForbiddenProblem();
        }

        if (!Guid.TryParse(idempotencyKey, out var key) || key == Guid.Empty)
        {
            return AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(
                AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, IdempotencyKeyHeader, "A UUID Idempotency-Key header is required."));
        }

        var result = await orders.CreateAsync(key, request, caller, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Replaces the details (dentist, patient reference, dates, notes). 409 <c>concurrency_conflict</c> for a stale <c>version</c>.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.OrdersEdit)]
    public async Task<ActionResult<OrderResponse>> Update(Guid id, UpdateOrderRequest request, CancellationToken cancellationToken) =>
        Result(await orders.UpdateAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>Replaces the lines; existing lines keep their price snapshot, new lines are priced now.</summary>
    [HttpPut("{id:guid}/items")]
    [RequirePermission(Permissions.OrdersEdit)]
    public async Task<ActionResult<OrderResponse>> ReplaceItems(Guid id, ReplaceOrderItemsRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices ? Result(await orders.ReplaceItemsAsync(id, request, caller, cancellationToken)) : ForbiddenProblem();
    }

    /// <summary>
    /// 403 <c>forbidden</c> for an action that also needs <c>Prices.View</c> (financial document data),
    /// checked here because the endpoint attribute takes one permission set (any of).
    /// </summary>
    private ObjectResult ForbiddenProblem() =>
        AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(AdministrationFailure.Forbidden, "forbidden"));

    /// <summary>Replaces the assigned employees (active users, including users without login).</summary>
    [HttpPut("{id:guid}/assignments")]
    [RequirePermission(Permissions.OrdersAssign)]
    public async Task<ActionResult<OrderResponse>> UpdateAssignments(Guid id, UpdateOrderAssignmentsRequest request, CancellationToken cancellationToken) =>
        Result(await orders.UpdateAssignmentsAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>
    /// A work-progress status change (T16): <c>Pending → InProgress</c>, <c>InProgress → Ready</c>,
    /// <c>Ready → InProgress</c> (rework), <c>Ready → Delivered</c>. Anything else is 409
    /// <c>order_transition_not_allowed</c>; cancelling and reopening have their own endpoints.
    /// </summary>
    [HttpPost("{id:guid}/status")]
    [RequirePermission(Permissions.OrdersUpdateStatus)]
    public async Task<ActionResult<OrderResponse>> ChangeStatus(Guid id, ChangeOrderStatusRequest request, CancellationToken cancellationToken) =>
        Result(await orders.ChangeStatusAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>Cancels a <c>Pending</c>, <c>InProgress</c> or <c>Ready</c> order with a reason (T16). The order and its number are kept.</summary>
    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(Permissions.OrdersCancel)]
    public async Task<ActionResult<OrderResponse>> Cancel(Guid id, OrderReasonRequest request, CancellationToken cancellationToken) =>
        Result(await orders.CancelAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>Reopens a <c>Delivered</c> order to <c>Ready</c> with a reason (T16).</summary>
    [HttpPost("{id:guid}/reopen")]
    [RequirePermission(Permissions.OrdersReopen)]
    public async Task<ActionResult<OrderResponse>> Reopen(Guid id, OrderReasonRequest request, CancellationToken cancellationToken) =>
        Result(await orders.ReopenAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>The caller's current permissions (read from the database on this request).</summary>
    private OrderCaller Caller()
    {
        var access = CurrentUserAccess.Get(HttpContext) ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");
        return new OrderCaller(
            access.UserId,
            access.HasPermission(Permissions.PricesView),
            access.HasPermission(Permissions.PricesOverride),
            access.HasPermission(Permissions.OrdersAssign));
    }

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

public static class OrdersConfiguration
{
    public static IServiceCollection AddDentalLabOrders(this IServiceCollection services)
    {
        services.AddScoped<DocumentNumberAllocator>();
        services.AddScoped<OrderService>();
        return services;
    }
}
