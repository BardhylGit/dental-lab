using DentalLab.Application.Reporting;
using DentalLab.Domain.Billing;
using DentalLab.Domain.Common;
using DentalLab.Domain.Orders;
using DentalLab.Infrastructure.Billing;
using DentalLab.Infrastructure.Orders;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Reporting;

/// <summary>
/// The dashboard (T31): read-only aggregate queries over orders, invoices and payments, computed by the
/// database on each request (counts and sums with <c>GROUP BY</c>; only the short deadline list returns
/// rows). Nothing is stored, cached or aggregated in the background, and no balance is kept: amounts are
/// derived from issued invoices and active payment allocations exactly as the billing module derives them.
/// Every date is a Europe/Tirane business date from the injected clock.
/// </summary>
public sealed class DashboardService(DentalLabDbContext db, TimeProvider timeProvider)
{
    public async Task<DashboardResponse> GetAsync(DashboardCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var today = BusinessCalendar.Today(timeProvider);
        var orders = caller.CanSeeOrders ? await OrdersAsync(today, cancellationToken) : null;
        var finance = caller.CanSeeInvoicedAmounts || caller.CanSeePaymentAmounts ? await FinanceAsync(today, caller, cancellationToken) : null;
        return new DashboardResponse(today, orders, finance);
    }

    private async Task<DashboardOrders> OrdersAsync(DateOnly today, CancellationToken cancellationToken)
    {
        var horizon = today.AddDays(DashboardLimits.DeadlineWindowDays);
        var open = db.Set<Order>().AsNoTracking()
            .Where(order => order.Status == OrderStatuses.Pending || order.Status == OrderStatuses.InProgress || order.Status == OrderStatuses.Ready);

        // One aggregate row; due dates are dates (no time zone), and orders without one never match a date condition.
        var counts = await open
            .GroupBy(order => 1)
            .Select(group => new
            {
                Active = group.Count(),
                DueToday = group.Count(order => order.DueDate == today),
                Overdue = group.Count(order => order.DueDate < today),
                Ready = group.Count(order => order.Status == OrderStatuses.Ready),
                Deadlines = group.Count(order => order.DueDate <= horizon),
            })
            .FirstOrDefaultAsync(cancellationToken);

        var deadlines = await open
            .Where(order => order.DueDate != null && order.DueDate <= horizon)
            .OrderBy(order => order.DueDate)
            .ThenBy(order => order.Number)
            .Take(DashboardLimits.MaxDeadlines)
            .Select(order => new DashboardDeadline(order.Id, order.Number, order.Customer!.Name, order.DueDate!.Value, order.Status))
            .ToListAsync(cancellationToken);

        return counts is null
            ? new DashboardOrders(0, 0, 0, 0, 0, [])
            : new DashboardOrders(counts.Active, counts.DueToday, counts.Overdue, counts.Ready, counts.Deadlines, deadlines);
    }

    private async Task<DashboardFinance> FinanceAsync(DateOnly today, DashboardCaller caller, CancellationToken cancellationToken)
    {
        var periodStart = new DateOnly(today.Year, today.Month, 1);
        IReadOnlyList<DashboardAmount>? invoiced = null;
        IReadOnlyList<DashboardAmount>? collected = null;
        IReadOnlyList<DashboardAmount>? outstanding = null;

        if (caller.CanSeeInvoicedAmounts)
        {
            var sums = await db.Set<Invoice>().AsNoTracking()
                .Where(invoice => invoice.Status == InvoiceStatuses.Issued && invoice.IssueDate >= periodStart && invoice.IssueDate <= today)
                .GroupBy(invoice => invoice.Currency)
                .Select(group => new { Currency = group.Key, Amount = group.Sum(invoice => invoice.Total) })
                .ToDictionaryAsync(row => row.Currency, row => row.Amount, cancellationToken);
            invoiced = PerCurrency(sums);
        }

        if (caller.CanSeePaymentAmounts)
        {
            var received = await db.Set<Payment>().AsNoTracking()
                .Where(payment => payment.Status == PaymentStatuses.Active && payment.PaymentDate >= periodStart && payment.PaymentDate <= today)
                .GroupBy(payment => payment.Currency)
                .Select(group => new { Currency = group.Key, Amount = group.Sum(payment => payment.Amount) })
                .ToDictionaryAsync(row => row.Currency, row => row.Amount, cancellationToken);
            collected = PerCurrency(received);

            // Outstanding = Σ issued totals − Σ active allocations on issued invoices, per currency. Allocations never
            // exceed what an invoice owes (D016), so this equals the sum of every issued invoice's outstanding amount.
            var issued = await db.Set<Invoice>().AsNoTracking()
                .Where(invoice => invoice.Status == InvoiceStatuses.Issued)
                .GroupBy(invoice => invoice.Currency)
                .Select(group => new { Currency = group.Key, Amount = group.Sum(invoice => invoice.Total) })
                .ToDictionaryAsync(row => row.Currency, row => row.Amount, cancellationToken);
            var paid = await db.Set<PaymentAllocation>().AsNoTracking()
                .Where(allocation => allocation.PaymentStatus == PaymentStatuses.Active && allocation.InvoiceStatus == InvoiceStatuses.Issued)
                .GroupBy(allocation => allocation.Currency)
                .Select(group => new { Currency = group.Key, Amount = group.Sum(allocation => allocation.Amount) })
                .ToDictionaryAsync(row => row.Currency, row => row.Amount, cancellationToken);
            outstanding = Currencies.Supported
                .Select(currency => new DashboardAmount(
                    currency,
                    Currencies.AtScale(currency, PaymentRules.Outstanding(issued.GetValueOrDefault(currency), paid.GetValueOrDefault(currency)))))
                .ToList();
        }

        return new DashboardFinance(periodStart, today, invoiced, collected, outstanding);
    }

    /// <summary>Both currencies in catalog order (ALL, EUR), zero when nothing matched; never added together.</summary>
    private static List<DashboardAmount> PerCurrency(Dictionary<string, decimal> sums) =>
        Currencies.Supported.Select(currency => new DashboardAmount(currency, Currencies.AtScale(currency, sums.GetValueOrDefault(currency)))).ToList();
}
