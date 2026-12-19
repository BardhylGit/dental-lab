using DentalLab.Domain.Billing;

namespace DentalLab.Domain.Tests.Billing;

public sealed class PaymentRulesTests
{
    [Theory]
    [InlineData("100", "0", "Unpaid")]
    [InlineData("100", "0.01", "PartiallyPaid")]
    [InlineData("100", "99.99", "PartiallyPaid")]
    [InlineData("100", "100", "Paid")]
    [InlineData("0", "0", "Paid")] // nothing owed
    public void ThePaymentStatusIsDerivedFromTotalAndActivePayments(string total, string paid, string expected) =>
        Assert.Equal(expected, PaymentRules.StatusOf(decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture), decimal.Parse(paid, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void OutstandingIsTotalMinusPaidWithoutRounding()
    {
        Assert.Equal(83355m, PaymentRules.Outstanding(83355m, 0m));
        Assert.Equal(0.01m, PaymentRules.Outstanding(125.35m, 125.34m));
        Assert.Equal(0m, PaymentRules.Outstanding(125.35m, 125.35m));
    }

    [Theory]
    [InlineData("Issued", true)]
    [InlineData("Draft", false)]
    [InlineData("Cancelled", false)]
    public void OnlyIssuedInvoicesReceivePayments(string status, bool expected) => Assert.Equal(expected, PaymentRules.AcceptsPayments(status));

    [Fact]
    public void OnlyAnActivePaymentCanBeReversedAndAReversalIsFinal()
    {
        Assert.True(PaymentRules.CanReverse(PaymentStatuses.Active));
        Assert.False(PaymentRules.CanReverse(PaymentStatuses.Reversed));
    }

    [Fact]
    public void MethodsAndStatusesAreExactAndClosed()
    {
        Assert.Equal(["Cash", "BankTransfer", "Other"], PaymentMethods.All);
        Assert.Equal(["Active", "Reversed"], PaymentStatuses.All);
        Assert.Equal(["Unpaid", "PartiallyPaid", "Paid"], InvoicePaymentStatuses.All);
        Assert.False(PaymentMethods.IsDefined("cash"));
        Assert.False(PaymentMethods.IsDefined("Card"));
        Assert.False(PaymentStatuses.IsDefined("Deleted"));
        Assert.False(InvoicePaymentStatuses.IsDefined("Overdue"));
    }
}
