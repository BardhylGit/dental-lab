using DentalLab.Domain.Quotations;

namespace DentalLab.Domain.Tests.Quotations;

public sealed class QuotationLifecycleTests
{
    [Fact]
    public void OnlyTheThreeApprovedStatusesExist()
    {
        Assert.Equal(["Draft", "Issued", "Cancelled"], QuotationStatuses.All);
        Assert.False(QuotationStatuses.IsDefined("Accepted"));
        Assert.False(QuotationStatuses.IsDefined("Expired"));
        Assert.False(QuotationStatuses.IsDefined("Converted"));
        Assert.False(QuotationStatuses.IsDefined("draft"));
        Assert.False(QuotationStatuses.IsDefined(null));
    }

    [Theory]
    [InlineData("Draft", true, true, true)]
    [InlineData("Issued", false, false, true)]
    [InlineData("Cancelled", false, false, false)]
    public void TheLifecycleFollowsTheStatus(string status, bool editable, bool issuable, bool cancellable)
    {
        Assert.Equal(editable, QuotationLifecycle.AllowsEdits(status));
        Assert.Equal(issuable, QuotationLifecycle.CanIssue(status));
        Assert.Equal(cancellable, QuotationLifecycle.CanCancel(status));
        Assert.False(QuotationLifecycle.CanCancel(status, converted: true)); // a converted quotation is never cancelled
    }

    [Theory]
    [InlineData("Issued", false, false, QuotationConversionRefusal.None)]
    [InlineData("Draft", false, false, QuotationConversionRefusal.Status)]
    [InlineData("Cancelled", false, false, QuotationConversionRefusal.Status)]
    [InlineData("Issued", true, false, QuotationConversionRefusal.CreatedFromOrder)]
    [InlineData("Issued", false, true, QuotationConversionRefusal.AlreadyConverted)]
    [InlineData("Issued", true, true, QuotationConversionRefusal.AlreadyConverted)]
    public void OnlyAnIssuedDirectQuotationIsConvertedOnce(string status, bool fromOrder, bool converted, QuotationConversionRefusal expected) =>
        Assert.Equal(expected, QuotationLifecycle.CheckConversion(status, fromOrder, converted));

    [Theory]
    [InlineData("Pending", true)]
    [InlineData("InProgress", true)]
    [InlineData("Ready", true)]
    [InlineData("Delivered", true)]
    [InlineData("Cancelled", false)]
    [InlineData("pending", false)]
    public void AQuotationIsCopiedFromEveryOrderStatusExceptCancelled(string orderStatus, bool accepted) =>
        Assert.Equal(accepted, QuotationLifecycle.AcceptsSourceOrder(orderStatus));
}
