using System.Text.Json.Serialization;

namespace DentalLab.Application.Reporting;

/// <summary>Fixed parameters of the dashboard (T31).</summary>
public static class DashboardLimits
{
    /// <summary>Open orders due up to this many days after today (and every overdue one) form the deadline list.</summary>
    public const int DeadlineWindowDays = 7;

    /// <summary>At most this many deadlines are listed (the earliest first); <see cref="DashboardOrders.DeadlineCount"/> gives the full count.</summary>
    public const int MaxDeadlines = 10;
}

/// <summary>
/// What the caller's current permissions (read from the database on this request) let the dashboard
/// show beyond <c>Dashboard.View</c>: order indicators (<c>Orders.View</c>), invoiced amounts
/// (<c>Invoices.View</c> and <c>Prices.View</c>), collected and outstanding amounts (<c>Payments.View</c>
/// and <c>Prices.View</c>). A section the caller may not see is never computed.
/// </summary>
public sealed record DashboardCaller(bool CanSeeOrders, bool CanSeeInvoices, bool CanSeePayments, bool CanSeePrices)
{
    public bool CanSeeInvoicedAmounts => CanSeeInvoices && CanSeePrices;

    public bool CanSeePaymentAmounts => CanSeePayments && CanSeePrices;
}

/// <summary>
/// <c>GET /api/dashboard</c> (T31): operational indicators computed by the server on each request from the
/// stored orders, invoices and payments (nothing is stored or cached). <see cref="Today"/> is the
/// Europe/Tirane business date every indicator uses. A section is omitted (not zero) when the caller may
/// not see it.
/// </summary>
public sealed record DashboardResponse(
    DateOnly Today,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DashboardOrders? Orders,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DashboardFinance? Finance);

/// <summary>
/// Order indicators (no amounts). Open orders are <c>Pending</c>, <c>InProgress</c> and <c>Ready</c>;
/// cancelled and delivered orders are never counted. <see cref="DueToday"/> and <see cref="Overdue"/> are
/// open orders whose due date is today or before today; orders without a due date have no deadline.
/// </summary>
public sealed record DashboardOrders(
    int Active,
    int DueToday,
    int Overdue,
    int Ready,
    int DeadlineCount,
    IReadOnlyList<DashboardDeadline> Deadlines);

/// <summary>An open order with a due date up to <see cref="DashboardLimits.DeadlineWindowDays"/> days from today (overdue included).</summary>
public sealed record DashboardDeadline(Guid Id, string Number, string CustomerName, DateOnly DueDate, string Status);

/// <summary>
/// Financial indicators, one entry per currency (ALL, then EUR; never added together or converted).
/// <see cref="Invoiced"/>: issued invoices with an issue date in the current business month up to today
/// (cancelled invoices excluded). <see cref="Collected"/>: active payments with a payment date in that
/// period (reversed payments excluded). <see cref="Outstanding"/>: what all issued invoices still owe now
/// (total minus active allocations). Each list is omitted without its permissions.
/// </summary>
public sealed record DashboardFinance(
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DashboardAmount>? Invoiced,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DashboardAmount>? Collected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DashboardAmount>? Outstanding);

/// <summary>An amount in one currency, at the currency's scale.</summary>
public sealed record DashboardAmount(string Currency, decimal Amount);
