using System.Text.Json.Serialization;
using DentalLab.Application.Orders;
using DentalLab.Domain.Billing;
using DentalLab.Domain.Common;
using FluentValidation;

namespace DentalLab.Application.Billing;

public static class InvoiceLimits
{
    public const int MaxPatientReferenceLength = OrderLimits.MaxPatientReferenceLength;
    public const int MaxNotesLength = OrderLimits.MaxNotesLength;
    public const int MaxSearchLength = OrderLimits.MaxSearchLength;

    /// <summary>Lines of a direct invoice (the same limit as an order or a quotation).</summary>
    public const int MaxItems = OrderLimits.MaxItems;

    /// <summary>Orders on one invoice (each with up to 100 lines), so a consolidated invoice stays bounded.</summary>
    public const int MaxOrders = 50;

    /// <summary>Cancellation reason, trimmed (the order and quotation limit).</summary>
    public const int MaxReasonLength = OrderLimits.MaxReasonLength;
}

/// <summary>Stable error codes of the invoice module (returned as ProblemDetails <c>code</c>).</summary>
public static class InvoiceErrorCodes
{
    /// <summary>409: only a draft can be edited (issued invoices are immutable).</summary>
    public const string NotEditable = "invoice_not_editable";

    /// <summary>409: the status doesn't allow the operation (issuing an invoice that isn't a draft, cancelling a cancelled one).</summary>
    public const string TransitionNotAllowed = "invoice_transition_not_allowed";

    /// <summary>409: the operation belongs to the other kind of invoice (lines of an order invoice, orders of a direct invoice).</summary>
    public const string KindMismatch = "invoice_kind_mismatch";

    /// <summary>409: a selected order isn't <c>Ready</c> or <c>Delivered</c> (any more).</summary>
    public const string OrderNotEligible = "invoice_order_not_eligible";

    /// <summary>409: a selected order is already on an active issued invoice.</summary>
    public const string OrderAlreadyInvoiced = "invoice_order_already_invoiced";

    /// <summary>409: the selected orders don't share one customer and one currency.</summary>
    public const string OrdersMismatch = "invoice_orders_mismatch";

    /// <summary>
    /// 409: billing-relevant data of a selected order (products, quantities, price snapshots, totals) differs
    /// from the draft's copy; the draft is never updated silently. Reload the orders into the draft and review it.
    /// </summary>
    public const string BillingDataChanged = "invoice_billing_data_changed";

    /// <summary>409: the laboratory name (required on every PDF) isn't set, so nothing can be issued.</summary>
    public const string LaboratorySettingsIncomplete = "laboratory_settings_incomplete";

    /// <summary>409: the <c>Idempotency-Key</c> was already used for another request (other invoice, version, user or operation).</summary>
    public const string IdempotencyKeyReused = OrderErrorCodes.IdempotencyKeyReused;

    /// <summary>409 (T24): the invoice was never issued, so it has no PDF (a draft or a cancelled draft).</summary>
    public const string NotIssued = "invoice_not_issued";

    /// <summary>503 (T24): the original PDF isn't available right now (still being generated or generation failed); retry later.</summary>
    public const string PdfUnavailable = "document_pdf_unavailable";

    /// <summary>409 (T26, D013): the invoice has active payment allocations; reverse those payments before cancelling it.</summary>
    public const string HasActivePayments = "invoice_has_active_payments";
}

/// <summary>
/// The caller of an invoice operation and what its current permissions (read from the database on this
/// request) allow beyond the endpoint permission: seeing amounts (<c>Prices.View</c>) and manual unit
/// prices on direct lines (<c>Prices.Override</c>).
/// </summary>
public sealed record InvoiceCaller(Guid UserId, bool CanSeePrices, bool CanOverridePrices);

// ---- Requests -------------------------------------------------------------------------------------

/// <summary>
/// A direct invoice line: a product, a positive whole <see cref="Quantity"/> and an optional manual
/// <see cref="UnitPrice"/> (needs <c>Prices.Override</c>). Prices, sources and totals are never accepted
/// from the client. <see cref="Id"/> identifies an existing line when the lines are replaced.
/// </summary>
public sealed record InvoiceItemRequest(Guid? Id, Guid ProductId, int Quantity, decimal? UnitPrice);

/// <summary><c>POST /api/invoices</c>: a direct draft (no order), priced by the server. Customer and currency are fixed.</summary>
public sealed record CreateInvoiceRequest(
    Guid CustomerId,
    Guid? DentistId,
    string Currency,
    string? PatientReference,
    string? Notes,
    IReadOnlyList<InvoiceItemRequest> Items);

/// <summary>
/// <c>POST /api/invoices/from-orders</c>: a draft invoicing these whole orders (one: individual; several:
/// consolidated). Customer and currency come from the orders, which must share them.
/// </summary>
public sealed record CreateInvoiceFromOrdersRequest(IReadOnlyList<Guid> OrderIds, string? Notes);

/// <summary><c>PUT /api/invoices/{id}</c>: the non-financial details of a draft (dentist and patient reference only on direct invoices).</summary>
public sealed record UpdateInvoiceRequest(Guid? DentistId, string? PatientReference, string? Notes, uint Version);

/// <summary><c>PUT /api/invoices/{id}/items</c>: the complete list of lines of a direct draft.</summary>
public sealed record ReplaceInvoiceItemsRequest(IReadOnlyList<InvoiceItemRequest> Items, uint Version);

/// <summary>
/// <c>PUT /api/invoices/{id}/orders</c>: the complete list of orders of an order draft. Every listed order
/// is copied again from its current state, so sending the same list refreshes a draft whose orders changed.
/// </summary>
public sealed record ReplaceInvoiceOrdersRequest(IReadOnlyList<Guid> OrderIds, uint Version);

/// <summary><c>POST /api/invoices/{id}/issue</c> (with an <c>Idempotency-Key</c> header): the version the caller reviewed.</summary>
public sealed record IssueInvoiceRequest(uint Version);

/// <summary><c>POST /api/invoices/{id}/cancel</c> (T24): a mandatory reason (trimmed, at most 500 characters) and the version the caller reviewed.</summary>
public sealed record CancelInvoiceRequest(string Reason, uint Version);

/// <summary>Filters for <c>GET /api/invoices</c>.</summary>
public sealed record InvoiceListFilter
{
    /// <summary>Case-insensitive "contains" match on the invoice number or the customer name.</summary>
    public string? Search { get; init; }

    public Guid? CustomerId { get; init; }

    public string? Status { get; init; }

    public string? Currency { get; init; }

    public string? Kind { get; init; }

    /// <summary>Invoices (any status) that contain this order.</summary>
    public Guid? OrderId { get; init; }

    /// <summary>Inclusive lower bound of the issue date (<c>yyyy-MM-dd</c>); drafts have none and are then left out.</summary>
    public DateOnly? IssueDateFrom { get; init; }

    /// <summary>Inclusive upper bound of the issue date (<c>yyyy-MM-dd</c>).</summary>
    public DateOnly? IssueDateTo { get; init; }
}

/// <summary>
/// Filters for <c>GET /api/invoices/eligible-orders</c>: <c>Ready</c>/<c>Delivered</c> orders not on an
/// active issued invoice. Advisory only: issuance checks everything again.
/// </summary>
public sealed record EligibleOrderFilter
{
    public Guid? CustomerId { get; init; }

    public string? Currency { get; init; }

    /// <summary>Case-insensitive "contains" match on the order number.</summary>
    public string? Search { get; init; }
}

// ---- Responses ------------------------------------------------------------------------------------

public sealed record InvoicePartyReference(Guid Id, string Name);

/// <summary>An order on the invoice (number only; the order itself needs <c>Orders.View</c>).</summary>
public sealed record InvoiceOrderReference(Guid Id, string Number);

/// <summary>The price snapshot and total of a line (only with <c>Prices.View</c>); null standard/suggested prices were missing.</summary>
public sealed record InvoiceItemPrices(decimal? StandardPrice, decimal? SuggestedPrice, decimal UnitPrice, string PriceSource, decimal LineTotal);

public sealed record InvoiceItemResponse(
    Guid Id,
    int LineNumber,
    InvoiceOrderReference? SourceOrder,
    Guid? SourceOrderItemId,
    Guid ProductId,
    string ProductCode,
    string ProductName,
    string ProductUnit,
    int Quantity,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InvoiceItemPrices? Prices);

/// <summary>
/// An invoice (T23). <see cref="Number"/> and <see cref="IssueDate"/> are null until it is issued (drafts
/// consume no number). Amounts (<c>items[].prices</c>, <see cref="Total"/>) are present only for callers
/// with <c>Prices.View</c>; without it the properties are omitted, never zero.
/// </summary>
public sealed record InvoiceResponse(
    Guid Id,
    string? Number,
    string Status,
    string Kind,
    InvoicePartyReference Customer,
    InvoicePartyReference? Dentist,
    string? PatientReference,
    string Currency,
    DateOnly? IssueDate,
    string? Notes,
    IReadOnlyList<InvoiceOrderReference> Orders,
    IReadOnlyList<InvoiceItemResponse> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Total,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? IssuedAt,
    uint Version)
{
    /// <summary>
    /// T26: the derived payment state of an issued invoice, only in <c>GET /api/invoices/{id}</c> for callers
    /// with <c>Payments.View</c> (amounts also need <c>Prices.View</c>); omitted for drafts, cancelled
    /// invoices, other callers and mutation responses.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InvoicePaymentState? Payment { get; init; }
}

/// <summary>A row of <c>GET /api/invoices</c>; <see cref="Total"/> only with <c>Prices.View</c>. No patient references.</summary>
public sealed record InvoiceSummaryResponse(
    Guid Id,
    string? Number,
    string Status,
    string Kind,
    InvoicePartyReference Customer,
    string Currency,
    DateOnly? IssueDate,
    int OrderCount,
    int ItemCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Total,
    DateTime CreatedAt)
{
    /// <summary>T26: as <see cref="InvoiceResponse.Payment"/> (issued invoices, <c>Payments.View</c>; amounts also <c>Prices.View</c>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InvoicePaymentState? Payment { get; init; }
}

/// <summary>An order that can be invoiced now (advisory); <see cref="Total"/> only with <c>Prices.View</c>. No patient reference.</summary>
public sealed record EligibleOrderResponse(
    Guid Id,
    string Number,
    InvoicePartyReference Customer,
    string Status,
    DateOnly ReceivedDate,
    string Currency,
    int ItemCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Total);

// ---- Validation -----------------------------------------------------------------------------------

/// <summary>Messages never repeat the submitted values (the patient reference must not appear in responses or logs).</summary>
public static class InvoiceMessages
{
    public const string Items = "A direct invoice needs between 1 and 100 lines.";
    public const string Orders = "Select between 1 and 50 distinct orders.";
    public const string Total = "The invoice total exceeds the largest supported amount.";
    public const string Status = "Unknown invoice status.";
    public const string Kind = "The kind must be Direct or Orders.";
    public const string IssueDateRange = "The end of the issue-date range can't be before its start.";
    public const string DirectOnly = "Only a direct invoice has a dentist and a patient reference; an order invoice takes them from its orders.";
    public const string UnknownOrder = "The order does not exist.";
}

/// <summary>Validates one direct line (shared by the request validators; internal so the assembly scan doesn't register it).</summary>
internal sealed class InvoiceItemRequestValidator : AbstractValidator<InvoiceItemRequest>
{
    public InvoiceItemRequestValidator(bool allowId)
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
        RuleFor(item => item.Quantity).GreaterThan(0).WithMessage(OrderMessages.Quantity);
        RuleFor(item => item.UnitPrice).InclusiveBetween(0m, Currencies.MaxAmount).When(item => item.UnitPrice is not null).WithMessage(OrderMessages.UnitPrice);
    }
}

public sealed class CreateInvoiceRequestValidator : AbstractValidator<CreateInvoiceRequest>
{
    public CreateInvoiceRequestValidator()
    {
        RuleFor(request => request.CustomerId).NotEmpty();
        RuleFor(request => request.DentistId).NotEqual(Guid.Empty).When(request => request.DentistId is not null);
        RuleFor(request => request.Currency).NotEmpty().Must(Currencies.IsSupported).WithMessage(OrderMessages.Currency);
        RuleFor(request => request.PatientReference).MaximumLength(InvoiceLimits.MaxPatientReferenceLength).WithMessage(OrderMessages.PatientReference);
        RuleFor(request => request.Notes).MaximumLength(InvoiceLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
        RuleFor(request => request.Items).Must(items => items is { Count: > 0 and <= InvoiceLimits.MaxItems }).WithMessage(InvoiceMessages.Items);
        RuleForEach(request => request.Items).NotNull().SetValidator(new InvoiceItemRequestValidator(allowId: false));
    }
}

public sealed class CreateInvoiceFromOrdersRequestValidator : AbstractValidator<CreateInvoiceFromOrdersRequest>
{
    public CreateInvoiceFromOrdersRequestValidator()
    {
        RuleFor(request => request.OrderIds).Must(InvoiceOrderIds.AreValid).WithMessage(InvoiceMessages.Orders);
        RuleFor(request => request.Notes).MaximumLength(InvoiceLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
    }
}

public sealed class UpdateInvoiceRequestValidator : AbstractValidator<UpdateInvoiceRequest>
{
    public UpdateInvoiceRequestValidator()
    {
        RuleFor(request => request.DentistId).NotEqual(Guid.Empty).When(request => request.DentistId is not null);
        RuleFor(request => request.PatientReference).MaximumLength(InvoiceLimits.MaxPatientReferenceLength).WithMessage(OrderMessages.PatientReference);
        RuleFor(request => request.Notes).MaximumLength(InvoiceLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
    }
}

public sealed class ReplaceInvoiceItemsRequestValidator : AbstractValidator<ReplaceInvoiceItemsRequest>
{
    public ReplaceInvoiceItemsRequestValidator()
    {
        RuleFor(request => request.Items).Must(items => items is { Count: > 0 and <= InvoiceLimits.MaxItems }).WithMessage(InvoiceMessages.Items);
        RuleFor(request => request.Items)
            .Must(items => items is null || items.Where(item => item?.Id is not null).GroupBy(item => item.Id).All(group => group.Count() == 1))
            .WithMessage(OrderMessages.DuplicateItemIds);
        RuleForEach(request => request.Items).NotNull().SetValidator(new InvoiceItemRequestValidator(allowId: true));
    }
}

public sealed class ReplaceInvoiceOrdersRequestValidator : AbstractValidator<ReplaceInvoiceOrdersRequest>
{
    public ReplaceInvoiceOrdersRequestValidator()
    {
        RuleFor(request => request.OrderIds).Must(InvoiceOrderIds.AreValid).WithMessage(InvoiceMessages.Orders);
    }
}

public sealed class CancelInvoiceRequestValidator : AbstractValidator<CancelInvoiceRequest>
{
    public CancelInvoiceRequestValidator()
    {
        RuleFor(request => request.Reason)
            .Must(reason => !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= InvoiceLimits.MaxReasonLength)
            .WithMessage(OrderMessages.Reason);
    }
}

public sealed class InvoiceListFilterValidator : AbstractValidator<InvoiceListFilter>
{
    public InvoiceListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(InvoiceLimits.MaxSearchLength);
        RuleFor(filter => filter.Status).Must(InvoiceStatuses.IsDefined).When(filter => filter.Status is not null).WithMessage(InvoiceMessages.Status);
        RuleFor(filter => filter.Kind).Must(InvoiceKinds.IsDefined).When(filter => filter.Kind is not null).WithMessage(InvoiceMessages.Kind);
        RuleFor(filter => filter.Currency).Must(currency => Currencies.IsSupported(currency!)).When(filter => filter.Currency is not null).WithMessage(OrderMessages.Currency);
        RuleFor(filter => filter.IssueDateTo).GreaterThanOrEqualTo(filter => filter.IssueDateFrom!.Value)
            .When(filter => filter.IssueDateFrom is not null && filter.IssueDateTo is not null).WithMessage(InvoiceMessages.IssueDateRange);
    }
}

public sealed class EligibleOrderFilterValidator : AbstractValidator<EligibleOrderFilter>
{
    public EligibleOrderFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(InvoiceLimits.MaxSearchLength);
        RuleFor(filter => filter.Currency).Must(currency => Currencies.IsSupported(currency!)).When(filter => filter.Currency is not null).WithMessage(OrderMessages.Currency);
    }
}

/// <summary>The order selection of an invoice: 1–50 distinct, non-empty order ids.</summary>
internal static class InvoiceOrderIds
{
    public static bool AreValid(IReadOnlyList<Guid>? orderIds) =>
        orderIds is { Count: > 0 and <= InvoiceLimits.MaxOrders }
        && orderIds.All(id => id != Guid.Empty)
        && orderIds.Distinct().Count() == orderIds.Count;
}
