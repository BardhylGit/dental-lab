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
}
