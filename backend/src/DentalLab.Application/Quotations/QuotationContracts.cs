using System.Text.Json.Serialization;
using DentalLab.Application.Orders;
using DentalLab.Domain.Common;
using DentalLab.Domain.Orders;
using DentalLab.Domain.Quotations;
using FluentValidation;

namespace DentalLab.Application.Quotations;

public static class QuotationLimits
{
    public const int MaxPatientReferenceLength = OrderLimits.MaxPatientReferenceLength;
    public const int MaxNotesLength = OrderLimits.MaxNotesLength;
    public const int MaxShadeLength = OrderLimits.MaxShadeLength;
    public const int MaxItems = OrderLimits.MaxItems;
    public const int MaxSearchLength = OrderLimits.MaxSearchLength;
    public const int MaxReasonLength = OrderLimits.MaxReasonLength;
}

/// <summary>Stable error codes of the quotation module (returned as ProblemDetails <c>code</c>).</summary>
public static class QuotationErrorCodes
{
    /// <summary>409: only a draft can be edited (issued quotations are immutable, cancelled ones terminal).</summary>
    public const string NotEditable = "quotation_not_editable";

    /// <summary>409: the status doesn't allow the operation (issuing a non-draft, cancelling a cancelled quotation).</summary>
    public const string TransitionNotAllowed = "quotation_transition_not_allowed";

    /// <summary>409: the laboratory name (required on every PDF) isn't set in the settings, so nothing can be issued.</summary>
    public const string LaboratorySettingsIncomplete = "laboratory_settings_incomplete";

    /// <summary>409: the <c>Idempotency-Key</c> was already used for another request (other quotation, version, user or operation).</summary>
    public const string IdempotencyKeyReused = OrderErrorCodes.IdempotencyKeyReused;

    /// <summary>409: a quotation can't be created from a cancelled order (T20 correction).</summary>
    public const string SourceOrderCancelled = "quotation_source_order_cancelled";

    /// <summary>409: the quotation was already converted into an order (no second conversion, no cancellation).</summary>
    public const string AlreadyConverted = "quotation_already_converted";

    /// <summary>409: a quotation created from an existing order is never converted into an order (D011).</summary>
    public const string CreatedFromOrder = "quotation_created_from_order";

    /// <summary>409: the quotation was never issued, so it has no PDF.</summary>
    public const string NotIssued = "quotation_not_issued";

    /// <summary>503: the original PDF isn't available right now (still being generated or generation failed); retry later.</summary>
    public const string PdfUnavailable = "document_pdf_unavailable";
}

/// <summary>
/// The caller of a quotation operation and what its current permissions (read from the database on this
/// request) allow beyond the endpoint permission: seeing amounts (<c>Prices.View</c>) and manual unit
/// prices (<c>Prices.Override</c>).
/// </summary>
public sealed record QuotationCaller(Guid UserId, bool CanSeePrices, bool CanOverridePrices);

// ---- Requests -------------------------------------------------------------------------------------

/// <summary>
/// A quotation line in a request (same rules as order lines): a positive whole <see cref="Quantity"/>
/// (defaulting to the number of <see cref="Teeth"/>), informational FDI teeth, arch and shade, and an
/// optional manual <see cref="UnitPrice"/> (needs <c>Prices.Override</c>). Prices, sources and totals are
/// never accepted from the client. <see cref="Id"/> identifies an existing line when the lines are replaced.
/// </summary>
public sealed record QuotationItemRequest(
    Guid? Id,
    Guid ProductId,
    int? Quantity,
    IReadOnlyList<int>? Teeth,
    string? Arch,
    string? Shade,
    decimal? UnitPrice);

/// <summary><c>POST /api/quotations</c>: a direct quotation (Draft, priced by the server). Customer and currency are fixed.</summary>
public sealed record CreateQuotationRequest(
    Guid CustomerId,
    Guid? DentistId,
    string Currency,
    string? PatientReference,
    DateOnly? ValidUntil,
    string? Notes,
    IReadOnlyList<QuotationItemRequest> Items);

/// <summary>
/// <c>POST /api/quotations/from-order</c>: a Draft copying the order's customer, dentist, patient
/// reference, currency and lines with their stored price snapshots (never repriced).
/// </summary>
public sealed record CreateQuotationFromOrderRequest(Guid OrderId, DateOnly? ValidUntil, string? Notes);

/// <summary><c>PUT /api/quotations/{id}</c>: the non-financial details of a draft.</summary>
public sealed record UpdateQuotationRequest(
    Guid? DentistId,
    string? PatientReference,
    DateOnly? ValidUntil,
    string? Notes,
    uint Version);

/// <summary><c>PUT /api/quotations/{id}/items</c>: the complete list of lines of a draft.</summary>
public sealed record ReplaceQuotationItemsRequest(IReadOnlyList<QuotationItemRequest> Items, uint Version);

/// <summary><c>POST /api/quotations/{id}/issue</c> (with an <c>Idempotency-Key</c> header): the version the caller reviewed.</summary>
public sealed record IssueQuotationRequest(uint Version);

/// <summary>
/// <c>POST /api/quotations/{id}/convert-to-order</c> (with an <c>Idempotency-Key</c> header): the version
/// the caller reviewed. Nothing else is accepted: the order copies the issued quotation.
/// </summary>
public sealed record ConvertQuotationRequest(uint Version);

/// <summary><c>POST /api/quotations/{id}/cancel</c>: a mandatory reason.</summary>
public sealed record QuotationReasonRequest(string Reason, uint Version);

/// <summary>Filters for <c>GET /api/quotations</c>.</summary>
public sealed record QuotationListFilter
{
    /// <summary>Case-insensitive "contains" match on the quotation number, customer name or patient reference.</summary>
    public string? Search { get; init; }

    public Guid? CustomerId { get; init; }

    public string? Status { get; init; }

    public string? Currency { get; init; }

    /// <summary>Inclusive lower bound of the issue date (<c>yyyy-MM-dd</c>); drafts have none and are then left out.</summary>
    public DateOnly? IssueDateFrom { get; init; }

    /// <summary>Inclusive upper bound of the issue date (<c>yyyy-MM-dd</c>).</summary>
    public DateOnly? IssueDateTo { get; init; }
}

// ---- Responses ------------------------------------------------------------------------------------

public sealed record QuotationPartyReference(Guid Id, string Name);

/// <summary>An order linked to a quotation: the order it was created from, or the order it was converted into.</summary>
public sealed record QuotationOrderReference(Guid Id, string Number);

/// <summary>The price snapshot and total of a line (only with <c>Prices.View</c>); null standard/suggested prices were missing.</summary>
public sealed record QuotationItemPrices(decimal? StandardPrice, decimal? SuggestedPrice, decimal UnitPrice, string PriceSource, decimal LineTotal);

public sealed record QuotationItemResponse(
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuotationItemPrices? Prices);

/// <summary>
/// A quotation (T20). <see cref="Number"/> and <see cref="IssueDate"/> are null until it is issued (drafts
/// consume no number). Amounts (<c>items[].prices</c>, <see cref="Total"/>) are present only for callers
/// with <c>Prices.View</c>; without it the properties are omitted.
/// </summary>
public sealed record QuotationResponse(
    Guid Id,
    string? Number,
    string Status,
    QuotationPartyReference Customer,
    QuotationPartyReference? Dentist,
    string? PatientReference,
    QuotationOrderReference? SourceOrder,
    string Currency,
    DateOnly? IssueDate,
    DateOnly? ValidUntil,
    string? Notes,
    IReadOnlyList<QuotationItemResponse> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Total,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? IssuedAt,
    uint Version,
    QuotationOrderReference? ConvertedOrder = null);

/// <summary>A row of <c>GET /api/quotations</c>; <see cref="Total"/> only with <c>Prices.View</c>.</summary>
public sealed record QuotationSummaryResponse(
    Guid Id,
    string? Number,
    string Status,
    QuotationPartyReference Customer,
    QuotationPartyReference? Dentist,
    string? PatientReference,
    QuotationOrderReference? SourceOrder,
    string Currency,
    DateOnly? IssueDate,
    DateOnly? ValidUntil,
    int ItemCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Total,
    DateTime CreatedAt,
    QuotationOrderReference? ConvertedOrder = null);

// ---- Validation -----------------------------------------------------------------------------------

/// <summary>Messages never repeat the submitted values (the patient reference must not appear in responses or logs).</summary>
public static class QuotationMessages
{
    public const string Items = "A quotation needs between 1 and 100 lines.";
    public const string Total = "The quotation total exceeds the largest supported amount.";
    public const string Status = "Unknown quotation status.";
    public const string IssueDateRange = "The end of the issue-date range can't be before its start.";
}

/// <summary>Validates one line (shared by the request validators; internal so the assembly scan doesn't register it).</summary>
internal sealed class QuotationItemRequestValidator : AbstractValidator<QuotationItemRequest>
{
    public QuotationItemRequestValidator(bool allowId)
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
        RuleFor(item => item.Shade).MaximumLength(QuotationLimits.MaxShadeLength).WithMessage(OrderMessages.Shade);
        RuleFor(item => item.UnitPrice).InclusiveBetween(0m, Currencies.MaxAmount).When(item => item.UnitPrice is not null).WithMessage(OrderMessages.UnitPrice);
    }
}

public sealed class CreateQuotationRequestValidator : AbstractValidator<CreateQuotationRequest>
{
    public CreateQuotationRequestValidator()
    {
        RuleFor(request => request.CustomerId).NotEmpty();
        RuleFor(request => request.DentistId).NotEqual(Guid.Empty).When(request => request.DentistId is not null);
        RuleFor(request => request.Currency).NotEmpty().Must(Currencies.IsSupported).WithMessage(OrderMessages.Currency);
        RuleFor(request => request.PatientReference).MaximumLength(QuotationLimits.MaxPatientReferenceLength).WithMessage(OrderMessages.PatientReference);
        RuleFor(request => request.Notes).MaximumLength(QuotationLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
        RuleFor(request => request.Items).Must(items => items is { Count: > 0 and <= QuotationLimits.MaxItems }).WithMessage(QuotationMessages.Items);
        RuleForEach(request => request.Items).NotNull().SetValidator(new QuotationItemRequestValidator(allowId: false));
    }
}

public sealed class CreateQuotationFromOrderRequestValidator : AbstractValidator<CreateQuotationFromOrderRequest>
{
    public CreateQuotationFromOrderRequestValidator()
    {
        RuleFor(request => request.OrderId).NotEmpty();
        RuleFor(request => request.Notes).MaximumLength(QuotationLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
    }
}

public sealed class UpdateQuotationRequestValidator : AbstractValidator<UpdateQuotationRequest>
{
    public UpdateQuotationRequestValidator()
    {
        RuleFor(request => request.DentistId).NotEqual(Guid.Empty).When(request => request.DentistId is not null);
        RuleFor(request => request.PatientReference).MaximumLength(QuotationLimits.MaxPatientReferenceLength).WithMessage(OrderMessages.PatientReference);
        RuleFor(request => request.Notes).MaximumLength(QuotationLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
    }
}

public sealed class ReplaceQuotationItemsRequestValidator : AbstractValidator<ReplaceQuotationItemsRequest>
{
    public ReplaceQuotationItemsRequestValidator()
    {
        RuleFor(request => request.Items).Must(items => items is { Count: > 0 and <= QuotationLimits.MaxItems }).WithMessage(QuotationMessages.Items);
        RuleFor(request => request.Items)
            .Must(items => items is null || items.Where(item => item?.Id is not null).GroupBy(item => item.Id).All(group => group.Count() == 1))
            .WithMessage(OrderMessages.DuplicateItemIds);
        RuleForEach(request => request.Items).NotNull().SetValidator(new QuotationItemRequestValidator(allowId: true));
    }
}

public sealed class QuotationReasonRequestValidator : AbstractValidator<QuotationReasonRequest>
{
    public QuotationReasonRequestValidator()
    {
        RuleFor(request => request.Reason)
            .Must(reason => !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= QuotationLimits.MaxReasonLength)
            .WithMessage(OrderMessages.Reason);
    }
}

public sealed class QuotationListFilterValidator : AbstractValidator<QuotationListFilter>
{
    public QuotationListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(QuotationLimits.MaxSearchLength);
        RuleFor(filter => filter.Status).Must(QuotationStatuses.IsDefined).When(filter => filter.Status is not null).WithMessage(QuotationMessages.Status);
        RuleFor(filter => filter.Currency).Must(currency => Currencies.IsSupported(currency!)).When(filter => filter.Currency is not null).WithMessage(OrderMessages.Currency);
        RuleFor(filter => filter.IssueDateTo).GreaterThanOrEqualTo(filter => filter.IssueDateFrom!.Value)
            .When(filter => filter.IssueDateFrom is not null && filter.IssueDateTo is not null).WithMessage(QuotationMessages.IssueDateRange);
    }
}
