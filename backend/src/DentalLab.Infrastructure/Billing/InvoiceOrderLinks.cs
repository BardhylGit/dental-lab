using DentalLab.Application.Orders;
using DentalLab.Domain.Billing;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Billing;

/// <summary>
/// The billing module's answer to "is this order on an active issued invoice?" (D005, T23), used by the
/// order module's restricted operations. The answer is derived from the invoice links (no order status,
/// no flag on the order). Called inside the caller's transaction.
/// </summary>
public sealed class InvoiceOrderLinks(DentalLabDbContext db)
{
    public Task<bool> IsActivelyInvoicedAsync(Guid orderId, CancellationToken cancellationToken) =>
        db.Set<InvoiceOrder>().AnyAsync(link => link.OrderId == orderId && link.InvoiceStatus == InvoiceStatuses.Issued, cancellationToken);

    /// <summary>
    /// The active issued invoice of the order (id and number only), or null (T25, order details). At most
    /// one exists (partial unique index <c>IX_invoice_orders_OrderId_active</c>); an issued invoice always
    /// has a number. Read-only, outside any transaction of the caller.
    /// </summary>
    public Task<OrderActiveInvoiceReference?> ActiveInvoiceAsync(Guid orderId, CancellationToken cancellationToken) =>
        db.Set<InvoiceOrder>().AsNoTracking()
            .Where(link => link.OrderId == orderId && link.InvoiceStatus == InvoiceStatuses.Issued)
            .Join(db.Set<Invoice>(), link => link.InvoiceId, invoice => invoice.Id, (link, invoice) => new { invoice.Id, invoice.Number })
            .Where(invoice => invoice.Number != null)
            .Select(invoice => new OrderActiveInvoiceReference(invoice.Id, invoice.Number!))
            .SingleOrDefaultAsync(cancellationToken);
}
