using DentalLab.Application.Common;

namespace DentalLab.Application.Tests.Common;

public sealed class PageRequestTests
{
    private readonly PageRequestValidator _validator = new();

    [Fact]
    public void DefaultsAreTheFirstPageOfTwenty()
    {
        var request = new PageRequest();

        Assert.Equal(1, request.Page);
        Assert.Equal(PageRequest.DefaultPageSize, request.PageSize);
        Assert.Equal(0, request.Skip);
        Assert.True(_validator.Validate(request).IsValid);
    }

    [Theory]
    [InlineData(2, 20, 20)]
    [InlineData(3, 50, 100)]
    public void SkipIsDerivedFromPageAndSize(int page, int pageSize, int expectedSkip)
    {
        Assert.Equal(expectedSkip, new PageRequest { Page = page, PageSize = pageSize }.Skip);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, PageRequest.MaxPageSize + 1)]
    [InlineData(PageRequest.MaxPage + 1, 20)]
    public void OutOfRangeValuesAreInvalid(int page, int pageSize)
    {
        Assert.False(_validator.Validate(new PageRequest { Page = page, PageSize = pageSize }).IsValid);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(45, 3)]
    [InlineData(40, 2)]
    public void TotalPagesRoundsUp(int totalCount, int expectedPages)
    {
        Assert.Equal(expectedPages, new PagedResult<int>([], 1, 20, totalCount).TotalPages);
    }
}
