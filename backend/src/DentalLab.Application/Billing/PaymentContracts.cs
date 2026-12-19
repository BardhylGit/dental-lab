using System.Text.Json.Serialization;
using DentalLab.Application.Orders;
using DentalLab.Domain.Billing;
using DentalLab.Domain.Common;
using FluentValidation;

namespace DentalLab.Application.Billing;

public static class PaymentLimits
{
    /// <summary>Invoices one payment is allocated to (the consolidated-invoice limit).</summary>
    public const int MaxAllocations = 50;

    /// <summary>Optional free reference of the payment (bank transfer reference, receipt number).</summary>
    public const int MaxReferenceLength = 100;

    public const int MaxNotesLength = OrderLimits.MaxNotesLength;

    /// <summary>Reversal reason, trimmed (the cancellation limit).</summary>
    public const int MaxReasonLength = OrderLimits.MaxReasonLength;

    public const int MaxSearchLength = OrderLimits.MaxSearchLength;

    /// <summary>The earliest accepted payment date (guards against mistyped years; there is no other lower bound).</summary>
    public static DateOnly EarliestPaymentDate { get; } = new(2000, 1, 1);
}

/// <summary>Stable error codes of payments (returned as ProblemDetails <c>code</c>).</summary>
public static class PaymentErrorCodes
{
    /// <summary>409: an allocated invoice isn't issued (a draft, or cancelled): only issued invoices are owed.</summary>
    public const string InvoiceNotPayable = "payment_invoice_not_payable";

    /// <summary>409: an allocated invoice belongs to another customer or is in another currency than the payment.</summary>
    public const string InvoicesMismatch = "payment_invoices_mismatch";

    /// <summary>409: an allocation is larger than what is still owed on its invoice (no overpayment, no credit).</summary>
    public const string ExceedsOutstanding = "payment_exceeds_outstanding";

    /// <summary>409: the payment is already reversed.</summary>
    public const string TransitionNotAllowed = "payment_transition_not_allowed";

    /// <summary>409: the <c>Idempotency-Key</c> was already used for another request (other content or user).</summary>
    public const string IdempotencyKeyReused = OrderErrorCodes.IdempotencyKeyReused;
}

/// <summary>
/// The caller of a payment operation and whether its current permissions (read from the database on this
/// request) let it see amounts (<c>Prices.View</c>).
/// </summary>
public sealed record PaymentCaller(Guid UserId, bool CanSeePrices);

// ---- Requests -------------------------------------------------------------------------------------

/// <summary>The part of a payment that settles one invoice.</summary>
public sealed record PaymentAllocationRequest(Guid InvoiceId, decimal Amount);

/// <summary>
/// <c>POST /api/payments</c> (with an <c>Idempotency-Key</c> header): a payment of one customer in one
/// currency, allocated in full to one or more of that customer's issued invoices in that currency.
/// <see cref="Amount"/> equals the sum of the allocations (no prepayment, overpayment or credit).
/// <see cref="PaymentDate"/> is a business date, today or in the past.
/// </summary>
public sealed record RecordPaymentRequest(
    Guid CustomerId,
    string Currency,
    decimal Amount,
    string Method,
    DateOnly? PaymentDate,
    string? Reference,
    string? Notes,
    IReadOnlyList<PaymentAllocationRequest> Allocations);

/// <summary><c>POST /api/payments/{id}/reverse</c>: a mandatory reason (trimmed, at most 500 characters) and the version the caller reviewed.</summary>
public sealed record ReversePaymentRequest(string Reason, uint Version);

/// <summary>Filters for <c>GET /api/payments</c>.</summary>
public sealed record PaymentListFilter
{
    public Guid? CustomerId { get; init; }

    public string? Currency { get; init; }

    public string? Status { get; init; }

    public string? Method { get; init; }

    /// <summary>Payments (any status) allocated to this invoice.</summary>
    public Guid? InvoiceId { get; init; }

    /// <summary>Inclusive lower bound of the payment date (<c>yyyy-MM-dd</c>).</summary>
    public DateOnly? PaymentDateFrom { get; init; }

    /// <summary>Inclusive upper bound of the payment date (<c>yyyy-MM-dd</c>).</summary>
    public DateOnly? PaymentDateTo { get; init; }
}

/// <summary>Filters for <c>GET /api/payments/outstanding-invoices</c>: issued invoices with something still owed.</summary>
public sealed record OutstandingInvoiceFilter
{
    public Guid? CustomerId { get; init; }

    public string? Currency { get; init; }

    /// <summary>Case-insensitive "contains" match on the invoice number.</summary>
    public string? Search { get; init; }
}

/// <summary><c>GET /api/payments/balances</c>: the customer whose balances are wanted.</summary>
public sealed record CustomerBalanceQuery
{
    public Guid CustomerId { get; init; }
}

// ---- Responses ------------------------------------------------------------------------------------

/// <summary>An invoice a payment is allocated to; <see cref="Amount"/> only with <c>Prices.View</c>.</summary>
public sealed record PaymentAllocationResponse(
    Guid InvoiceId,
    string InvoiceNumber,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount);

/// <summary>
/// A payment (T26). Amounts (<see cref="Amount"/>, allocation amounts) are present only for callers with
/// <c>Prices.View</c>; without it the properties are omitted, never zero. A reversed payment keeps its
/// allocations as history; they no longer count towards the invoices.
/// </summary>
public sealed record PaymentResponse(
    Guid Id,
    InvoicePartyReference Customer,
    string Currency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount,
    string Method,
    DateOnly PaymentDate,
    string? Reference,
    string? Notes,
    string Status,
    IReadOnlyList<PaymentAllocationResponse> Allocations,
    DateTime CreatedAt,
    DateTime? ReversedAt,
    string? ReversalReason,
    uint Version);

/// <summary>A row of <c>GET /api/payments</c>; <see cref="Amount"/> only with <c>Prices.View</c>.</summary>
public sealed record PaymentSummaryResponse(
    Guid Id,
    InvoicePartyReference Customer,
    string Currency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount,
    string Method,
    DateOnly PaymentDate,
    string? Reference,
    string Status,
    IReadOnlyList<string> InvoiceNumbers,
    DateTime CreatedAt);

/// <summary>
/// The derived payment state of an issued invoice (D016), on invoice responses for callers with
/// <c>Payments.View</c>; the amounts also need <c>Prices.View</c> (omitted otherwise, never zero).
/// </summary>
public sealed record InvoicePaymentState(
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PaidAmount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? OutstandingAmount);

/// <summary>An issued invoice with something still owed (<c>Payments.View</c> + <c>Prices.View</c>).</summary>
public sealed record OutstandingInvoiceResponse(
    Guid Id,
    string Number,
    InvoicePartyReference Customer,
    string Currency,
    DateOnly IssueDate,
    decimal Total,
    decimal PaidAmount,
    decimal OutstandingAmount,
    string PaymentStatus);

/// <summary>One currency of a customer's balance; amounts are never totalled across currencies.</summary>
public sealed record CurrencyBalanceResponse(
    string Currency,
    decimal InvoicedAmount,
    decimal PaidAmount,
    decimal OutstandingAmount,
    int IssuedInvoiceCount,
    int OpenInvoiceCount);

/// <summary>
/// A customer's balance per currency (issued invoices only; drafts and cancelled invoices don't count;
/// reversed payments don't count). Currencies without issued invoices are omitted.
/// </summary>
public sealed record CustomerBalanceResponse(Guid CustomerId, IReadOnlyList<CurrencyBalanceResponse> Balances);

// ---- Validation -----------------------------------------------------------------------------------

public static class PaymentMessages
{
    public const string Amount = "The amount must be positive and have no more decimals than the currency allows (ALL 0, EUR 2).";
    public const string Method = "The method must be Cash, BankTransfer or Other.";
    public const string Status = "Unknown payment status.";
    public const string PaymentDate = "A payment date is required; it can't be in the future or before 2000-01-01.";
    public const string Allocations = "Allocate the payment to between 1 and 50 distinct invoices.";
    public const string AllocationSum = "The allocations must add up to the payment amount exactly.";
    public const string Reference = "The reference can have at most 100 characters.";
    public const string DateRange = "The end of the payment-date range can't be before its start.";
    public const string UnknownInvoice = "The invoice does not exist.";
}

public sealed class RecordPaymentRequestValidator : AbstractValidator<RecordPaymentRequest>
{
    public RecordPaymentRequestValidator()
    {
        RuleFor(request => request.CustomerId).NotEmpty();
        RuleFor(request => request.Currency).NotEmpty().Must(Currencies.IsSupported).WithMessage(OrderMessages.Currency);
        RuleFor(request => request.Amount)
            .Must((request, amount) => IsPositiveAmount(request.Currency, amount))
            .When(request => Currencies.IsSupported(request.Currency))
            .WithMessage(PaymentMessages.Amount);
        RuleFor(request => request.Method).Must(PaymentMethods.IsDefined).WithMessage(PaymentMessages.Method);
        RuleFor(request => request.PaymentDate)
            .Must(date => date is { } value && value >= PaymentLimits.EarliestPaymentDate)
            .WithMessage(PaymentMessages.PaymentDate);
        RuleFor(request => request.Reference).MaximumLength(PaymentLimits.MaxReferenceLength).WithMessage(PaymentMessages.Reference);
        RuleFor(request => request.Notes).MaximumLength(PaymentLimits.MaxNotesLength).WithMessage(OrderMessages.Notes);
        RuleFor(request => request.Allocations)
            .Must(allocations => allocations is { Count: > 0 and <= PaymentLimits.MaxAllocations }
                && allocations.All(allocation => allocation is not null && allocation.InvoiceId != Guid.Empty)
                && allocations.Select(allocation => allocation.InvoiceId).Distinct().Count() == allocations.Count)
            .WithMessage(PaymentMessages.Allocations);
        RuleForEach(request => request.Allocations).NotNull().SetValidator(request => new PaymentAllocationRequestValidator(request.Currency));
        RuleFor(request => request.Allocations)
            .Must((request, allocations) => allocations.Sum(allocation => allocation.Amount) == request.Amount)
            .When(request => request.Allocations is { Count: > 0 } allocations && allocations.All(allocation => allocation is not null)
                && Currencies.IsSupported(request.Currency) && IsPositiveAmount(request.Currency, request.Amount)
                && allocations.All(allocation => IsPositiveAmount(request.Currency, allocation.Amount)))
            .WithMessage(PaymentMessages.AllocationSum);
    }

    /// <summary>A positive amount within range at the currency's scale (never rounded).</summary>
    internal static bool IsPositiveAmount(string currency, decimal amount) => amount > 0 && Currencies.IsValidAmount(currency, amount);
}

/// <summary>Validates one allocation in the payment's currency (internal so the assembly scan doesn't register it).</summary>
internal sealed class PaymentAllocationRequestValidator : AbstractValidator<PaymentAllocationRequest>
{
    public PaymentAllocationRequestValidator(string? currency)
    {
        RuleFor(allocation => allocation.Amount)
            .Must(amount => amount > 0 && (!Currencies.IsSupported(currency) || RecordPaymentRequestValidator.IsPositiveAmount(currency!, amount)))
            .WithMessage(PaymentMessages.Amount);
    }
}

public sealed class ReversePaymentRequestValidator: AbstractValidator<ReversePaymentRequest>
{
    public ReversePaymentRequestValidator()
    {
        RuleFor(request => request.Reason)
            .Must(reason => !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= PaymentLimits.MaxReasonLength)
            .WithMessage(OrderMessages.Reason);
    }
}

public sealed class PaymentListFilterValidator : AbstractValidator<PaymentListFilter>
{
    public PaymentListFilterValidator()
    {
        RuleFor(filter => filter.Status).Must(PaymentStatuses.IsDefined).When(filter => filter.Status is not null).WithMessage(PaymentMessages.Status);
        RuleFor(filter => filter.Method).Must(PaymentMethods.IsDefined).When(filter => filter.Method is not null).WithMessage(PaymentMessages.Method);
        RuleFor(filter => filter.Currency).Must(currency => Currencies.IsSupported(currency!)).When(filter => filter.Currency is not null).WithMessage(OrderMessages.Currency);
        RuleFor(filter => filter.PaymentDateTo).GreaterThanOrEqualTo(filter => filter.PaymentDateFrom!.Value)
            .When(filter => filter.PaymentDateFrom is not null && filter.PaymentDateTo is not null).WithMessage(PaymentMessages.DateRange);
    }
}

public sealed class OutstandingInvoiceFilterValidator : AbstractValidator<OutstandingInvoiceFilter>
{
    public OutstandingInvoiceFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(PaymentLimits.MaxSearchLength);
        RuleFor(filter => filter.Currency).Must(currency => Currencies.IsSupported(currency!)).When(filter => filter.Currency is not null).WithMessage(OrderMessages.Currency);
    }
}

public sealed class CustomerBalanceQueryValidator : AbstractValidator<CustomerBalanceQuery>
{
    public CustomerBalanceQueryValidator()
    {
        RuleFor(query => query.CustomerId).NotEmpty();
    }
}
