using DentalLab.Domain.Common;

namespace DentalLab.Domain.Tests.Common;

public sealed class CurrenciesTests
{
    [Theory]
    [InlineData("ALL")]
    [InlineData("EUR")]
    public void TheTwoMvpCurrenciesAreSupported(string code) => Assert.True(Currencies.IsSupported(code));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("eur")]
    [InlineData("All")]
    [InlineData("USD")]
    [InlineData(" EUR")]
    [InlineData("LEK")]
    public void AnythingElseIsRejected(string? code) => Assert.False(Currencies.IsSupported(code));

    [Fact]
    public void SupportedListsExactlyAllAndEur() => Assert.Equal(["ALL", "EUR"], Currencies.Supported);
}
