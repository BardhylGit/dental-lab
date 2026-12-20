using DentalLab.Application.Reporting;

namespace DentalLab.Application.Tests.Reporting;

public sealed class DashboardContractTests
{
    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(false, true, true, false, true)]
    [InlineData(true, true, true, true, true)]
    public void FinancialAmountsNeedTheDataPermissionAndPricesView(bool invoices, bool payments, bool prices, bool expectInvoiced, bool expectPayments)
    {
        var caller = new DashboardCaller(CanSeeOrders: true, invoices, payments, prices);

        Assert.Equal(expectInvoiced, caller.CanSeeInvoicedAmounts);
        Assert.Equal(expectPayments, caller.CanSeePaymentAmounts);
    }

    [Fact]
    public void TheDeadlineWindowAndListAreSmallAndFixed()
    {
        Assert.Equal(7, DashboardLimits.DeadlineWindowDays);
        Assert.Equal(10, DashboardLimits.MaxDeadlines);
    }
}
