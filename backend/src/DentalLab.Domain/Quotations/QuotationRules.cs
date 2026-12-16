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
/// T21 adds the one-time conversion of issued direct quotations into orders; it must then also refuse
/// cancelling a converted quotation (D011) in <see cref="CanCancel"/>'s callers.
/// </remarks>
public static class QuotationLifecycle
{
    /// <summary>Content (details, lines, prices) may change only while the quotation is a draft.</summary>
    public static bool AllowsEdits(string status) => status == QuotationStatuses.Draft;

    public static bool CanIssue(string status) => status == QuotationStatuses.Draft;

    /// <summary>Drafts and issued quotations can be cancelled (with a reason); a cancelled one can't be cancelled again.</summary>
    public static bool CanCancel(string status) => status is QuotationStatuses.Draft or QuotationStatuses.Issued;
}
