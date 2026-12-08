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

    [Fact]
    public void TheScaleIsZeroForLekAndTwoForEuro()
    {
        Assert.Equal(0, Currencies.Scale("ALL"));
        Assert.Equal(2, Currencies.Scale("EUR"));
        Assert.Throws<ArgumentException>(() => Currencies.Scale("USD"));
    }

    [Theory]
    [InlineData("ALL", "0", true)]
    [InlineData("ALL", "1500", true)]
    [InlineData("ALL", "1500.00", true)]
    [InlineData("ALL", "1500.5", false)]
    [InlineData("ALL", "-1", false)]
    [InlineData("EUR", "0", true)]
    [InlineData("EUR", "12.5", true)]
    [InlineData("EUR", "12.55", true)]
    [InlineData("EUR", "12.555", false)]
    [InlineData("EUR", "-0.01", false)]
    [InlineData("EUR", "9999999999999999.99", true)]
    [InlineData("EUR", "10000000000000000", false)]
    [InlineData("USD", "10", false)]
    public void AmountsFollowTheCurrencyScale(string currency, string amount, bool valid) =>
        Assert.Equal(valid, Currencies.IsValidAmount(currency, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
}
