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
    }
}
