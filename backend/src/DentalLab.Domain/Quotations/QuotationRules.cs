namespace DentalLab.Domain.Quotations;

/// <summary>Quotation statuses (D011). No Accepted, Rejected, Expired or Converted status exists.</summary>
public static class QuotationStatuses
{
    public const string Draft = "Draft";
    public const string Issued = "Issued";
    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> All { get; } = [Draft, Issued, Cancelled];

    public static bool IsDefined(string? status) => status is Draft or Issued or Cancelled;
}

/// <summary>
/// The quotation lifecycle (D011, D013, T20): <c>Draft → Issued</c> (numbered, immutable),
/// <c>Draft → Cancelled</c>, <c>Issued → Cancelled</c>. <c>Cancelled</c> is terminal. Only a draft can be
/// edited. <c>ValidUntil</c> is informational and never changes the status.
/// </summary>
/// <remarks>
/// Conversion (T21, D011): only an <c>Issued</c> quotation created directly (not from an order) is
/// converted, once, into a new order; the quotation stays <c>Issued</c> (no Converted status) and can no
/// longer be cancelled, even if the order is later cancelled.
/// </remarks>
public static class QuotationLifecycle
{
    /// <summary>Content (details, lines, prices) may change only while the quotation is a draft.</summary>
    public static bool AllowsEdits(string status) => status == QuotationStatuses.Draft;

    public static bool CanIssue(string status) => status == QuotationStatuses.Draft;

    /// <summary>Drafts and issued quotations can be cancelled (with a reason); a cancelled or converted one can't.</summary>
    public static bool CanCancel(string status, bool converted = false) =>
        !converted && status is QuotationStatuses.Draft or QuotationStatuses.Issued;

    /// <summary>The status allows conversion into an order (only <c>Issued</c>); see <see cref="CheckConversion"/> for the other rules.</summary>
    public static bool CanConvert(string status) => status == QuotationStatuses.Issued;

    /// <summary>Why a quotation can't be converted into an order (D011), or <see cref="QuotationConversionRefusal.None"/>.</summary>
    public static QuotationConversionRefusal CheckConversion(string status, bool createdFromOrder, bool converted) =>
        converted ? QuotationConversionRefusal.AlreadyConverted
        : !CanConvert(status) ? QuotationConversionRefusal.Status
        : createdFromOrder ? QuotationConversionRefusal.CreatedFromOrder
        : QuotationConversionRefusal.None;

    /// <summary>
    /// A quotation may be copied from an order in every status except <c>Cancelled</c> (D011 amendment,
    /// T20 correction). Quotations copied before the order was cancelled stay valid.
    /// </summary>
    public static bool AcceptsSourceOrder(string orderStatus) =>
        Orders.OrderStatuses.IsDefined(orderStatus) && orderStatus != Orders.OrderStatuses.Cancelled;
}

public enum QuotationConversionRefusal
{
    None,

    /// <summary>Not issued (a draft or a cancelled quotation).</summary>
    Status,

    /// <summary>Created from an existing order: never converted (D011).</summary>
    CreatedFromOrder,

    /// <summary>Already converted (one order per quotation).</summary>
    AlreadyConverted,
}
