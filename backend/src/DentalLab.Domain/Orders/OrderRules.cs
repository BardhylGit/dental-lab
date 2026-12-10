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
