using DentalLab.Domain.Catalog;

namespace DentalLab.Domain.Tests.Catalog;

public sealed class PricingTests
{
    private static readonly Guid Product = Guid.NewGuid();

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("100", null, "100", PriceSources.Standard)]
    [InlineData(null, "80", "80", PriceSources.Customer)]
    [InlineData("100", "80", "80", PriceSources.Customer)]
    [InlineData("100", "0", "0", PriceSources.Customer)]
    [InlineData("0", null, "0", PriceSources.Standard)]
    public void TheCustomerPriceWinsThenTheStandardPrice(string? standard, string? customer, string? suggested, string? source)
    {
        var price = new ResolvedPrice(Product, "EUR", Parse(standard), Parse(customer));

        Assert.Equal(Parse(suggested), price.SuggestedPrice);
        Assert.Equal(source, price.Source);
        Assert.Equal(suggested is null, price.IsMissing);
    }

    [Fact]
    public void AMissingPriceHasNoSnapshotAndIsNeverZero() =>
        Assert.Null(PriceSnapshot.For(new ResolvedPrice(Product, "ALL", null, null), manualPrice: null));

    [Fact]
    public void TheSnapshotKeepsStandardSuggestedFinalAndSource()
    {
        var price = new ResolvedPrice(Product, "ALL", 15000m, 12000m);

        Assert.Equal(new PriceSnapshot("ALL", 15000m, 12000m, 12000m, PriceSources.Customer), PriceSnapshot.For(price, null));
        Assert.Equal(new PriceSnapshot("ALL", 15000m, 12000m, 11000m, PriceSources.Manual), PriceSnapshot.For(price, 11000m));
        Assert.Equal(new PriceSnapshot("ALL", null, null, 500m, PriceSources.Manual), PriceSnapshot.For(new ResolvedPrice(Product, "ALL", null, null), 500m));
    }

    [Theory]
    [InlineData("ALL", "10.5")]
    [InlineData("EUR", "10.555")]
    [InlineData("EUR", "-1")]
    public void AManualPriceMustFollowTheCurrencyScale(string currency, string manual) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => PriceSnapshot.For(new ResolvedPrice(Product, currency, 1m, null), Parse(manual)));

    private static decimal? Parse(string? value) => value is null ? null : decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
