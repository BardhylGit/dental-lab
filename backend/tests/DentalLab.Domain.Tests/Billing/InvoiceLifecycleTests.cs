using DentalLab.Domain.Billing;
using DentalLab.Domain.Orders;

namespace DentalLab.Domain.Tests.Billing;

public sealed class InvoiceLifecycleTests
{
    [Fact]
    public void OnlyTheThreeApprovedStatusesExist()
    {
        Assert.Equal(["Draft", "Issued", "Cancelled"], InvoiceStatuses.All);
        Assert.False(InvoiceStatuses.IsDefined("Paid"));
        Assert.False(InvoiceStatuses.IsDefined("PartiallyPaid"));
        Assert.False(InvoiceStatuses.IsDefined("Overdue"));
        Assert.False(InvoiceStatuses.IsDefined("issued"));
        Assert.False(InvoiceStatuses.IsDefined(null));
    }

    [Fact]
    public void AnInvoiceIsEitherDirectOrOfOrders()
    {
        Assert.Equal(["Direct", "Orders"], InvoiceKinds.All);
        Assert.False(InvoiceKinds.IsDefined("Consolidated"));
        Assert.False(InvoiceKinds.IsDefined(null));
    }

    [Theory]
    [InlineData("Draft", true, true, true)]
    [InlineData("Issued", false, false, true)]
    [InlineData("Cancelled", false, false, false)]
    [InlineData("issued", false, false, false)]
    public void OnlyADraftIsEditedAndIssuedAndOnlyACancelledInvoiceCantBeCancelled(string status, bool editable, bool issuable, bool cancellable)
    {
        Assert.Equal(editable, InvoiceLifecycle.AllowsEdits(status));
        Assert.Equal(issuable, InvoiceLifecycle.CanIssue(status));
        Assert.Equal(cancellable, InvoiceLifecycle.CanCancel(status));
    }

    [Theory]
    [InlineData("Pending", false)]
    [InlineData("InProgress", false)]
    [InlineData("Ready", true)]
    [InlineData("Delivered", true)]
    [InlineData("Cancelled", false)]
    [InlineData("ready", false)]
    public void OnlyFinishedOrdersAreInvoiced(string orderStatus, bool accepted) =>
        Assert.Equal(accepted, InvoiceLifecycle.AcceptsOrder(orderStatus));

    [Fact]
    public void AnInvoicedOrderMayOnlyBeDelivered()
    {
        Assert.True(InvoiceLifecycle.AllowsWhileInvoiced(OrderStatuses.Ready, OrderStatuses.Delivered, OrderOperation.ChangeStatus));

        foreach (var transition in OrderLifecycle.Transitions.Where(transition => !(transition.From == OrderStatuses.Ready && transition.To == OrderStatuses.Delivered)))
        {
            Assert.False(InvoiceLifecycle.AllowsWhileInvoiced(transition.From, transition.To, transition.Operation), $"{transition.From} → {transition.To}");
        }

        Assert.False(InvoiceLifecycle.AllowsWhileInvoiced(OrderStatuses.Ready, OrderStatuses.InProgress, OrderOperation.ChangeStatus)); // rework
        Assert.False(InvoiceLifecycle.AllowsWhileInvoiced(OrderStatuses.Delivered, OrderStatuses.Ready, OrderOperation.Reopen));
        Assert.False(InvoiceLifecycle.AllowsWhileInvoiced(OrderStatuses.Ready, OrderStatuses.Cancelled, OrderOperation.Cancel));
    }
}
