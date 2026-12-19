namespace DentalLab.Domain.Billing;

/// <summary>
/// Invoice statuses (D012). There is no Paid, PartiallyPaid or Overdue status: the payment state is
/// derived from payment allocations (T26) and never set on the invoice.
/// </summary>
public static class InvoiceStatuses
{
    public const string Draft = "Draft";
    public const string Issued = "Issued";
    public const string Cancelled = "Cancelled";

    public static IReadOnlyList<string> All { get; } = [Draft, Issued, Cancelled];

    public static bool IsDefined(string? status) => status is Draft or Issued or Cancelled;
}

/// <summary>
/// How an invoice gets its lines (D012). A <see cref="Direct"/> invoice has lines priced by the resolver
/// and no order; an <see cref="Orders"/> invoice copies whole Ready/Delivered orders (one order: an
/// individual invoice; several: a consolidated one). The two are never mixed on one invoice.
/// </summary>
public static class InvoiceKinds
{
    public const string Direct = "Direct";
    public const string Orders = "Orders";

    public static IReadOnlyList<string> All { get; } = [Direct, Orders];

    public static bool IsDefined(string? kind) => kind is Direct or Orders;
}

/// <summary>
/// The invoice lifecycle (D012, D013): <c>Draft → Issued</c> (numbered, immutable) and
/// <c>Draft/Issued → Cancelled</c> (T24, terminal; an issued invoice keeps its number, snapshots and PDF
/// and releases its order links). Only a draft is edited; drafts reserve no order.
/// </summary>
public static class InvoiceLifecycle
{
    /// <summary>Content (details, lines, selected orders) may change only while the invoice is a draft.</summary>
    public static bool AllowsEdits(string status) => status == InvoiceStatuses.Draft;

    public static bool CanIssue(string status) => status == InvoiceStatuses.Draft;

    /// <summary>
    /// Whether the status allows cancellation (D013): a draft or an issued invoice; never a cancelled one.
    /// The payment guard (no active payment allocations, T26) is checked by the service under the invoice lock.
    /// </summary>
    public static bool CanCancel(string status) => status is InvoiceStatuses.Draft or InvoiceStatuses.Issued;

    /// <summary>
    /// Whether an order in <paramref name="orderStatus"/> may be invoiced (D012): only finished work,
    /// <c>Ready</c> or <c>Delivered</c>. <c>Pending</c>, <c>InProgress</c> and <c>Cancelled</c> orders can't.
    /// </summary>
    public static bool AcceptsOrder(string orderStatus) =>
        orderStatus is Domain.Orders.OrderStatuses.Ready or Domain.Orders.OrderStatuses.Delivered;

    /// <summary>
    /// Whether an order on an active issued invoice may still make this status change (D005): only
    /// <c>Ready → Delivered</c>. Rework (<c>Ready → InProgress</c>), reopening and cancellation are refused
    /// until the invoice is cancelled.
    /// </summary>
    public static bool AllowsWhileInvoiced(string from, string to, Domain.Orders.OrderOperation operation) =>
        operation == Domain.Orders.OrderOperation.ChangeStatus
        && from == Domain.Orders.OrderStatuses.Ready
        && to == Domain.Orders.OrderStatuses.Delivered;
}
