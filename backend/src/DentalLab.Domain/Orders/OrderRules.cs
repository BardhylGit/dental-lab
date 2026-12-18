namespace DentalLab.Domain.Orders;

/// <summary>
/// Order statuses (D005). T15 creates every order as <see cref="Pending"/>; the transitions
/// (including rework <c>Ready → InProgress</c> and reopening <c>Delivered → Ready</c>) belong to T16.
/// </summary>
public static class OrderStatuses
{
    public const string Pending = "Pending";
    public const string InProgress = "InProgress";
    public const string Ready = "Ready";
    public const string Delivered = "Delivered";
    public const string Cancelled = "Cancelled";

    /// <summary>The status of a newly created order.</summary>
    public const string Initial = Pending;

    public static IReadOnlyList<string> All { get; } = [Pending, InProgress, Ready, Delivered, Cancelled];

    public static bool IsDefined(string? status) => status is Pending or InProgress or Ready or Delivered or Cancelled;
}

/// <summary>The lifecycle operations that change an order's status (T16), each with its own permission.</summary>
public enum OrderOperation
{
    /// <summary>A work-progress transition (<c>Orders.UpdateStatus</c>), including rework <c>Ready → InProgress</c>.</summary>
    ChangeStatus,

    /// <summary>Cancellation with a reason (<c>Orders.Cancel</c>); <c>Cancelled</c> is terminal.</summary>
    Cancel,

    /// <summary>Reopening <c>Delivered → Ready</c> with a reason (<c>Orders.Reopen</c>).</summary>
    Reopen,
}

/// <summary>One permitted status change and the operation that performs it.</summary>
public readonly record struct OrderTransition(string From, string To, OrderOperation Operation);

/// <summary>
/// The order lifecycle (D005, T16): the only place that decides which status changes and which edits
/// are allowed. Everything not listed is rejected. Invoicing never changes the status; the extra limits
/// for orders on an active issued invoice (only <c>Ready → Delivered</c>, no rework, reopening,
/// cancellation or financial edits) are <see cref="Billing.InvoiceLifecycle.AllowsWhileInvoiced"/> (T23).
/// </summary>
public static class OrderLifecycle
{
    /// <summary>Every permitted transition.</summary>
    public static IReadOnlyList<OrderTransition> Transitions { get; } =
    [
        new(OrderStatuses.Pending, OrderStatuses.InProgress, OrderOperation.ChangeStatus),
        new(OrderStatuses.InProgress, OrderStatuses.Ready, OrderOperation.ChangeStatus),
        new(OrderStatuses.Ready, OrderStatuses.InProgress, OrderOperation.ChangeStatus),
        new(OrderStatuses.Ready, OrderStatuses.Delivered, OrderOperation.ChangeStatus),
        new(OrderStatuses.Delivered, OrderStatuses.Ready, OrderOperation.Reopen),
        new(OrderStatuses.Pending, OrderStatuses.Cancelled, OrderOperation.Cancel),
        new(OrderStatuses.InProgress, OrderStatuses.Cancelled, OrderOperation.Cancel),
        new(OrderStatuses.Ready, OrderStatuses.Cancelled, OrderOperation.Cancel),
    ];

    /// <summary>Whether <paramref name="operation"/> may change the status from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static bool IsAllowed(string from, string to, OrderOperation operation) => Transitions.Contains(new OrderTransition(from, to, operation));

    /// <summary>The target of a cancellation or reopening (the operation decides it), or null for a status change.</summary>
    public static string? TargetOf(OrderOperation operation) => operation switch
    {
        OrderOperation.Cancel => OrderStatuses.Cancelled,
        OrderOperation.Reopen => OrderStatuses.Ready,
        _ => null,
    };

    /// <summary>
    /// Financial values (lines, quantities, prices) may change only while the order is not
    /// <c>Delivered</c> and not <c>Cancelled</c> (D005). Customer and currency never change (T15).
    /// </summary>
    public static bool AllowsFinancialEdits(string status) => status is OrderStatuses.Pending or OrderStatuses.InProgress or OrderStatuses.Ready;

    /// <summary>Non-financial details and assignments may change in every status except the terminal <c>Cancelled</c>.</summary>
    public static bool AllowsEdits(string status) => OrderStatuses.IsDefined(status) && status != OrderStatuses.Cancelled;

    /// <summary>
    /// Attachments may be added or removed in every status except the terminal <c>Cancelled</c> (T18);
    /// they are never financial data, and the attachments of every order stay readable.
    /// </summary>
    public static bool AllowsAttachmentChanges(string status) => AllowsEdits(status);
}

/// <summary>The optional, informational arch of an order line (D004): upper, lower or both jaws.</summary>
public static class DentalArches
{
    public const string Upper = "Upper";
    public const string Lower = "Lower";
    public const string Both = "Both";

    public static IReadOnlyList<string> All { get; } = [Upper, Lower, Both];

    public static bool IsDefined(string? arch) => arch is Upper or Lower or Both;
}

/// <summary>
/// Permanent teeth in FDI notation (D004): quadrants 1–4, positions 1–8 (11–18, 21–28, 31–38, 41–48).
/// Deciduous teeth are not used. Teeth are informational: a line's quantity is independent of them and
/// only defaults to their count.
/// </summary>
public static class FdiTeeth
{
    /// <summary>Every permanent tooth, in ascending order (32 teeth).</summary>
    public static IReadOnlyList<int> Permanent { get; } =
        [.. Enumerable.Range(1, 4).SelectMany(quadrant => Enumerable.Range(1, 8).Select(position => (quadrant * 10) + position))];

    public static bool IsPermanent(int tooth) => tooth / 10 is >= 1 and <= 4 && tooth % 10 is >= 1 and <= 8;

    /// <summary>Every tooth is a permanent FDI tooth and none is listed twice.</summary>
    public static bool AreValid(IReadOnlyCollection<int>? teeth) =>
        teeth is null || (teeth.All(IsPermanent) && teeth.Distinct().Count() == teeth.Count);

    /// <summary>The teeth in ascending order without duplicates (how a line stores them).</summary>
    public static int[] Normalize(IEnumerable<int>? teeth) => teeth is null ? [] : [.. teeth.Distinct().Order()];
}
