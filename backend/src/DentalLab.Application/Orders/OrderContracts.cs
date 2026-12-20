using System.Text.Json.Serialization;
using DentalLab.Domain.Common;
using DentalLab.Domain.Orders;
using FluentValidation;

namespace DentalLab.Application.Orders;

public static class OrderLimits
{
    public const int MaxPatientReferenceLength = 100;
    public const int MaxNotesLength = 2000;
    public const int MaxShadeLength = 20;
    public const int MaxItems = 100;
    public const int MaxAssignees = 20;
    public const int MaxSearchLength = 100;
    public const int MaxReasonLength = 500;
}

/// <summary>Stable error codes of the order module (returned as ProblemDetails <c>code</c>).</summary>
public static class OrderErrorCodes
{
    /// <summary>409: a user being newly assigned to an order is inactive (users without login may be assigned).</summary>
    public const string AssigneeInactive = "assignee_inactive";

    /// <summary>409: the <c>Idempotency-Key</c> was already used for a different order request (another payload or another user).</summary>
    public const string IdempotencyKeyReused = "idempotency_key_reused";

    /// <summary>409: the lifecycle doesn't allow this status change from the order's current status (T16, D005).</summary>
    public const string TransitionNotAllowed = "order_transition_not_allowed";

    /// <summary>409: the order's status doesn't allow this change (cancelled orders; financial edits of delivered orders) (T16).</summary>
    public const string NotEditable = "order_not_editable";

    /// <summary>
    /// 409: the order is on an active issued invoice (T23, D005): only <c>Ready → Delivered</c> is allowed;
    /// rework, reopening, cancellation and line edits wait until the invoice is cancelled.
    /// </summary>
    public const string Invoiced = "order_invoiced";
}

/// <summary>
/// The caller of an order operation and what its current permissions (read from the database on this
/// request) allow beyond the endpoint permission: seeing amounts (<c>Prices.View</c>), manual unit
/// prices (<c>Prices.Override</c>) and assigning employees (<c>Orders.Assign</c>).
/// </summary>
public sealed record OrderCaller(Guid UserId, bool CanSeePrices, bool CanOverridePrices, bool CanAssign);

// ---- Requests -------------------------------------------------------------------------------------

/// <summary>
/// An order line in a request. <see cref="Quantity"/> is a positive whole number; when omitted it
/// defaults to the number of <see cref="Teeth"/> (then at least one tooth is required). Teeth (FDI
/// 11–48) and <see cref="Arch"/> are informational. <see cref="UnitPrice"/> is an optional manual price
/// (needs <c>Prices.Override</c>); prices, sources and totals are never accepted from the client.
/// <see cref="Id"/> identifies an existing line when the lines are replaced; it is never sent on creation.
/// </summary>
public sealed record OrderItemRequest(
    Guid? Id,
    Guid ProductId,
    int? Quantity,
    IReadOnlyList<int>? Teeth,
    string? Arch,
    string? Shade,
    decimal? UnitPrice);

/// <summary>
/// <c>POST /api/orders</c> (with an <c>Idempotency-Key</c> header). <see cref="ReceivedDate"/> defaults to
/// today's business date (Europe/Tirane). The customer and currency are fixed at creation.
/// </summary>
public sealed record CreateOrderRequest(
    Guid CustomerId,
    Guid? DentistId,
    string Currency,
    string? PatientReference,
    DateOnly? ReceivedDate,
    DateOnly? DueDate,
    string? Notes,
    IReadOnlyList<OrderItemRequest> Items,
    IReadOnlyList<Guid>? AssigneeIds);

/// <summary><c>PUT /api/orders/{id}</c>: the order's non-financial details.</summary>
public sealed record UpdateOrderRequest(
    Guid? DentistId,
    string? PatientReference,
    DateOnly ReceivedDate,
    DateOnly? DueDate,
    string? Notes,
    uint Version);

/// <summary>
/// <c>PUT /api/orders/{id}/items</c>: the complete list of lines. Existing lines (with <c>id</c>) keep
/// their price snapshot; omitted lines are removed; lines without <c>id</c> are added and priced now.
/// </summary>
public sealed record ReplaceOrderItemsRequest(IReadOnlyList<OrderItemRequest> Items, uint Version);

/// <summary><c>PUT /api/orders/{id}/assignments</c>: the complete list of assigned employees.</summary>
public sealed record UpdateOrderAssignmentsRequest(IReadOnlyList<Guid> AssigneeIds, uint Version);

/// <summary>
/// <c>POST /api/orders/{id}/status</c>: a work-progress transition (<c>Pending → InProgress</c>,
/// <c>InProgress → Ready</c>, <c>Ready → InProgress</c> rework, <c>Ready → Delivered</c>). Cancelling and
/// reopening have their own operations.
/// </summary>
public sealed record ChangeOrderStatusRequest(string Status, uint Version);

/// <summary><c>POST /api/orders/{id}/cancel</c> and <c>POST /api/orders/{id}/reopen</c>: a mandatory reason.</summary>
public sealed record OrderReasonRequest(string Reason, uint Version);

/// <summary>Filters for <c>GET /api/orders</c>.</summary>
public sealed record OrderListFilter
{
    /// <summary>Case-insensitive "contains" match on the order number, customer name or patient reference.</summary>
    public string? Search { get; init; }

    public Guid? CustomerId { get; init; }

    public string? Status { get; init; }

    /// <summary>
    /// When true, cancelled orders are left out (server-side, before paging; T31 fix for the inventory
    /// order picker, which may link any order that isn't cancelled).
    /// </summary>
    public bool ExcludeCancelled { get; init; }

    public Guid? AssigneeId { get; init; }

    /// <summary>
    /// Inclusive lower bound of the due date (a business date, <c>yyyy-MM-dd</c>; T17). With either bound,
    /// orders without a due date are left out.
    /// </summary>
    public DateOnly? DueDateFrom { get; init; }

    /// <summary>Inclusive upper bound of the due date (<c>yyyy-MM-dd</c>).</summary>
    public DateOnly? DueDateTo { get; init; }
}

/// <summary>
/// <c>GET /api/orders/price-preview</c> (T17): the prices a new line of a product would get now for the
/// customer in the currency. Read-only; the order operations resolve prices again and are authoritative.
/// </summary>
public sealed record OrderPricePreviewQuery
{
    public Guid CustomerId { get; init; }

    public string? Currency { get; init; }

    public IReadOnlyList<Guid>? ProductIds { get; init; }
}

/// <summary><c>GET /api/orders/assignable-users</c> (T17): active employees, by name.</summary>
public sealed record AssignableUserFilter
{
    public string? Search { get; init; }
}

// ---- Responses ------------------------------------------------------------------------------------

public sealed record OrderPartyReference(Guid Id, string Name);

/// <summary>
/// The price snapshot and total of a line (present only for callers with <c>Prices.View</c>).
/// <see cref="StandardPrice"/> and <see cref="SuggestedPrice"/> are null when there was no such price.
/// </summary>
public sealed record OrderItemPrices(decimal? StandardPrice, decimal? SuggestedPrice, decimal UnitPrice, string PriceSource, decimal LineTotal);

public sealed record OrderItemResponse(
    Guid Id,
    int LineNumber,
    Guid ProductId,
    string ProductCode,
    string ProductName,
    string ProductUnit,
    int Quantity,
    IReadOnlyList<int> Teeth,
    string? Arch,
    string? Shade,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OrderItemPrices? Prices);

/// <summary>
/// An order (T15). Amounts (<c>items[].prices</c>, <see cref="Total"/>) are present only for callers with
/// <c>Prices.View</c>; without it the properties are omitted entirely. <see cref="Version"/> is the
/// optimistic-concurrency token of the order and its lines and assignments.
/// </summary>
public sealed record OrderResponse(
    Guid Id,
    string Number,
    OrderPartyReference Customer,
    OrderPartyReference? Dentist,
    string? PatientReference,
    DateOnly ReceivedDate,
    DateOnly? DueDate,
    string? Notes,
    string Currency,
    string Status,
    IReadOnlyList<OrderItemResponse> Items,
    IReadOnlyList<OrderPartyReference> Assignees,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Total,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    uint Version,
    OrderSourceQuotationReference? SourceQuotation = null,
    bool Invoiced = false,
    OrderActiveInvoiceReference? ActiveInvoice = null);

/// <summary>
/// The quotation an order was converted from (T22): only its id and number, no amounts. Set only in
/// <c>GET /api/orders/{id}</c> for callers with <c>Quotations.View</c>; null otherwise (also in the
/// responses of order mutations, which leave the immutable conversion link unchanged).
/// </summary>
public sealed record OrderSourceQuotationReference(Guid Id, string Number);

/// <summary>
/// The active issued invoice of an order (T25): only its id and number, no amounts. Set only in
/// <c>GET /api/orders/{id}</c> for callers with <c>Invoices.View</c>; null otherwise. Every order response
/// (reads and mutations) carries the non-financial <see cref="OrderResponse.Invoiced"/> flag instead, so
/// the UI can mirror the D005 restrictions for every order viewer.
/// </summary>
public sealed record OrderActiveInvoiceReference(Guid Id, string Number);

/// <summary>A row of <c>GET /api/orders</c>; <see cref="Total"/> only with <c>Prices.View</c>. <see cref="Assignees"/> since T17.</summary>
public sealed record OrderSummaryResponse(
    Guid Id,
    string Number,
    OrderPartyReference Customer,
    OrderPartyReference? Dentist,
    string? PatientReference,
    DateOnly ReceivedDate,
    DateOnly? DueDate,
    string Currency,
    string Status,
    int ItemCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Total,
    DateTime CreatedAt,
    IReadOnlyList<OrderPartyReference> Assignees);

/// <summary>
/// The configured prices of one product (T17 preview, same rules as <c>PriceResolver</c>): null amounts
/// are missing prices (never zero); <see cref="Source"/> is <c>Customer</c>, <c>Standard</c> or null (missing).
/// </summary>
public sealed record OrderPricePreviewItem(Guid ProductId, decimal? StandardPrice, decimal? SuggestedPrice, string? Source);

// ---- Validation -----------------------------------------------------------------------------------

/// <summary>Messages never repeat the submitted values (the patient reference must not appear in responses or logs).</summary>
public static class OrderMessages
{
    public const string Currency = "The currency must be ALL or EUR.";
    public const string PatientReference = "The patient reference may have at most 100 characters.";
    public const string Notes = "The notes may have at most 2000 characters.";
    public const string Dates = "The due date can't be before the received date.";
    public const string ReceivedDate = "The received date is required.";
    public const string Items = "An order needs between 1 and 100 lines.";
    public const string ItemId = "A line id is only used when replacing the lines of an existing order.";
    public const string DuplicateItemIds = "A line may be listed only once.";
    public const string Quantity = "The quantity must be a positive whole number.";
    public const string QuantityOrTeeth = "Enter a quantity or select teeth.";
    public const string Teeth = "Teeth must be distinct permanent FDI teeth (11–18, 21–28, 31–38, 41–48).";
    public const string Arch = "The arch must be Upper, Lower or Both.";
    public const string Shade = "The shade may have at most 20 characters.";
    public const string UnitPrice = "The unit price must be non-negative with no more decimals than the currency allows (ALL 0, EUR 2).";
    public const string Assignees = "Assignees must be distinct users (at most 20).";
    public const string Total = "The order total exceeds the largest supported amount.";
    public const string Status = "Unknown order status.";
    public const string Reason = "A reason of at most 500 characters is required.";
    public const string PreviewProducts = "Between 1 and 100 product ids are required.";
    public const string DueDateRange = "The end of the due-date range can't be before its start.";
}

public sealed class ChangeOrderStatusRequestValidator : AbstractValidator<ChangeOrderStatusRequest>
{
    public ChangeOrderStatusRequestValidator()
    {
        RuleFor(request => request.Status).Must(OrderStatuses.IsDefined).WithMessage(OrderMessages.Status);
    }
}

public sealed class OrderReasonRequestValidator : AbstractValidator<OrderReasonRequest>
{
    public OrderReasonRequestValidator()
    {
        RuleFor(request => request.Reason)
            .Must(reason => !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= OrderLimits.MaxReasonLength)
            .WithMessage(OrderMessages.Reason);
    }
}

/// <summary>Validates one line; internal so the assembly scan doesn't register it (it is used by the request validators).</summary>
internal sealed class OrderItemRequestValidator : AbstractValidator<OrderItemRequest>
{
    public OrderItemRequestValidator(bool allowId)
    {
        if (!allowId)
        {
            RuleFor(item => item.Id).Null().WithMessage(OrderMessages.ItemId);
        }
        else
        {
            RuleFor(item => item.Id).NotEqual(Guid.Empty).When(item => item.Id is not null);
        }

        RuleFor(item => item.ProductId).NotEmpty();
        RuleFor(item => item.Quantity).GreaterThan(0).When(item => item.Quantity is not null).WithMessage(OrderMessages.Quantity);
        RuleFor(item => item.Quantity).NotNull().When(item => item.Teeth is null || item.Teeth.Count == 0).WithMessage(OrderMessages.QuantityOrTeeth);
        RuleFor(item => item.Teeth).Must(teeth => FdiTeeth.AreValid(teeth)).WithMessage(OrderMessages.Teeth);
        RuleFor(item => item.Arch).Must(DentalArches.IsDefined).When(item => item.Arch is not null).WithMessage(OrderMessages.Arch);
        RuleFor(item => item.Shade).MaximumLength(OrderLimits.MaxShadeLength).WithMessage(OrderMessages.Shade);
        RuleFor(item => item.UnitPrice).InclusiveBetween(0m, Currencies.MaxAmount).When(item => item.UnitPrice is not null).WithMessage(OrderMessages.UnitPrice);
    }
}

public sealed class CreateOrderRequestValidator : AbstractValidator<CreateOrderRequest>
{
    public CreateOrderRequestValidator()
    {
        RuleFor(request => request.CustomerId).NotEmpty();
        RuleFor(request => request.DentistId).NotEqual(Guid.Empty).When(request => request.DentistId is not null);
        RuleFor(request => request.Currency).NotEmpty().Must(Currencies.IsSupported).WithMessage(OrderMessages.Currency);
        RuleFor(request => request.PatientReference).MaximumLength(OrderLimits.MaxPatientReferenceLength).WithMessage(OrderMessages.PatientReference);
        RuleFor(request => request.Notes).MaximumLength(OrderLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
        RuleFor(request => request.DueDate).GreaterThanOrEqualTo(request => request.ReceivedDate!.Value)
            .When(request => request.DueDate is not null && request.ReceivedDate is not null).WithMessage(OrderMessages.Dates);
        RuleFor(request => request.Items).Must(items => items is { Count: > 0 and <= OrderLimits.MaxItems }).WithMessage(OrderMessages.Items);
        RuleForEach(request => request.Items).NotNull().SetValidator(new OrderItemRequestValidator(allowId: false));
        RuleFor(request => request.AssigneeIds).Must(OrderValidation.ValidAssignees).WithMessage(OrderMessages.Assignees);
    }
}

public sealed class UpdateOrderRequestValidator : AbstractValidator<UpdateOrderRequest>
{
    public UpdateOrderRequestValidator()
    {
        RuleFor(request => request.DentistId).NotEqual(Guid.Empty).When(request => request.DentistId is not null);
        RuleFor(request => request.PatientReference).MaximumLength(OrderLimits.MaxPatientReferenceLength).WithMessage(OrderMessages.PatientReference);
        RuleFor(request => request.Notes).MaximumLength(OrderLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
        RuleFor(request => request.ReceivedDate).NotEqual(default(DateOnly)).WithMessage(OrderMessages.ReceivedDate);
        RuleFor(request => request.DueDate).GreaterThanOrEqualTo(request => request.ReceivedDate)
            .When(request => request.DueDate is not null).WithMessage(OrderMessages.Dates);
    }
}

public sealed class ReplaceOrderItemsRequestValidator : AbstractValidator<ReplaceOrderItemsRequest>
{
    public ReplaceOrderItemsRequestValidator()
    {
        RuleFor(request => request.Items).Must(items => items is { Count: > 0 and <= OrderLimits.MaxItems }).WithMessage(OrderMessages.Items);
        RuleFor(request => request.Items)
            .Must(items => items is null || items.Where(item => item?.Id is not null).GroupBy(item => item.Id).All(group => group.Count() == 1))
            .WithMessage(OrderMessages.DuplicateItemIds);
        RuleForEach(request => request.Items).NotNull().SetValidator(new OrderItemRequestValidator(allowId: true));
    }
}

public sealed class UpdateOrderAssignmentsRequestValidator : AbstractValidator<UpdateOrderAssignmentsRequest>
{
    public UpdateOrderAssignmentsRequestValidator()
    {
        RuleFor(request => request.AssigneeIds).NotNull().Must(OrderValidation.ValidAssignees).WithMessage(OrderMessages.Assignees);
    }
}

public sealed class OrderListFilterValidator : AbstractValidator<OrderListFilter>
{
    public OrderListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(OrderLimits.MaxSearchLength);
        RuleFor(filter => filter.Status).Must(OrderStatuses.IsDefined).When(filter => filter.Status is not null).WithMessage(OrderMessages.Status);
        RuleFor(filter => filter.DueDateTo).GreaterThanOrEqualTo(filter => filter.DueDateFrom!.Value)
            .When(filter => filter.DueDateFrom is not null && filter.DueDateTo is not null).WithMessage(OrderMessages.DueDateRange);
    }
}

public sealed class OrderPricePreviewQueryValidator : AbstractValidator<OrderPricePreviewQuery>
{
    public OrderPricePreviewQueryValidator()
    {
        RuleFor(query => query.CustomerId).NotEmpty();
        RuleFor(query => query.Currency).NotEmpty().Must(currency => Currencies.IsSupported(currency!)).WithMessage(OrderMessages.Currency);
        RuleFor(query => query.ProductIds)
            .Must(ids => ids is { Count: > 0 and <= OrderLimits.MaxItems } && !ids.Contains(Guid.Empty))
            .WithMessage(OrderMessages.PreviewProducts);
    }
}

public sealed class AssignableUserFilterValidator : AbstractValidator<AssignableUserFilter>
{
    public AssignableUserFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(OrderLimits.MaxSearchLength);
    }
}

internal static class OrderValidation
{
    public static bool ValidAssignees(IReadOnlyList<Guid>? assignees) =>
        assignees is null || (assignees.Count <= OrderLimits.MaxAssignees && !assignees.Contains(Guid.Empty) && assignees.Distinct().Count() == assignees.Count);
}
