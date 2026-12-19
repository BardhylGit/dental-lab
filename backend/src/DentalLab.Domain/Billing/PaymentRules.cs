namespace DentalLab.Domain.Billing;

/// <summary>How a payment was received (D016). No integration with any payment system.</summary>
public static class PaymentMethods
{
    public const string Cash = "Cash";
    public const string BankTransfer = "BankTransfer";
    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = [Cash, BankTransfer, Other];

    public static bool IsDefined(string? method) => method is Cash or BankTransfer or Other;
}

/// <summary>
/// Payment statuses (D016): a payment is <see cref="Active"/> from recording until it is
/// <see cref="Reversed"/> (with a reason; terminal). Payments are never deleted; a reversed payment and
/// its allocations stay as history and no longer count towards any invoice.
/// </summary>
public static class PaymentStatuses
{
    public const string Active = "Active";
    public const string Reversed = "Reversed";

    public static IReadOnlyList<string> All { get; } = [Active, Reversed];

    public static bool IsDefined(string? status) => status is Active or Reversed;
}

/// <summary>
/// The payment state of an issued invoice (D016), derived from its active allocations and never stored or
/// set by hand. Drafts and cancelled invoices have no payment state.
/// </summary>
public static class InvoicePaymentStatuses
{
    public const string Unpaid = "Unpaid";
    public const string PartiallyPaid = "PartiallyPaid";
    public const string Paid = "Paid";

    public static IReadOnlyList<string> All { get; } = [Unpaid, PartiallyPaid, Paid];

    public static bool IsDefined(string? status) => status is Unpaid or PartiallyPaid or Paid;
}

/// <summary>Payment rules (D016, D013).</summary>
public static class PaymentRules
{
    /// <summary>Only an issued invoice receives payments (a draft isn't a debt; a cancelled invoice is no longer owed).</summary>
    public static bool AcceptsPayments(string invoiceStatus) => invoiceStatus == InvoiceStatuses.Issued;

    /// <summary>Only an active payment can be reversed; a reversal is final.</summary>
    public static bool CanReverse(string paymentStatus) => paymentStatus == PaymentStatuses.Active;

    /// <summary>
    /// What is still owed on an invoice of <paramref name="total"/> with <paramref name="paid"/> in active
    /// allocations. Allocations never exceed the total (database guard), so this is never negative.
    /// </summary>
    public static decimal Outstanding(decimal total, decimal paid) => total - paid;

    /// <summary>
    /// The derived payment status: <c>Paid</c> when nothing is owed (also an invoice with a zero total),
    /// <c>Unpaid</c> when nothing was paid, otherwise <c>PartiallyPaid</c>.
    /// </summary>
    public static string StatusOf(decimal total, decimal paid) =>
        paid >= total ? InvoicePaymentStatuses.Paid
        : paid <= 0 ? InvoicePaymentStatuses.Unpaid
        : InvoicePaymentStatuses.PartiallyPaid;
}
