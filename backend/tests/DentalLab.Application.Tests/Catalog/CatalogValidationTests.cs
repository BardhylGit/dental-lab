using DentalLab.Application.Catalog;

namespace DentalLab.Application.Tests.Catalog;

public sealed class CatalogValidationTests
{
    [Theory]
    [InlineData(" kz-01 ", "KZ-01")]
    [InlineData("pr_1.a", "PR_1.A")]
    [InlineData(null, "")]
    public void CodesAreTrimmedAndUpperCased(string? input, string expected) =>
        Assert.Equal(expected, CatalogFormats.NormalizeCode(input));

    [Theory]
    [InlineData("KZ-01", true)]
    [InlineData("kz_01.b", true)]
    [InlineData("-KZ", false)]
    [InlineData("K Z", false)]
    [InlineData("KZ/1", false)]
    [InlineData("", false)]
    public void CodesHaveLettersDigitsAndSeparators(string code, bool valid) =>
        Assert.Equal(valid, CatalogFormats.IsValidCode(code));

    [Fact]
    public void AValidProductPasses() =>
        Assert.True(new CreateProductRequestValidator().Validate(new CreateProductRequest("KZ-01", "Kurorë zirkoni", "copë", null)).IsValid);

    [Fact]
    public void ProductFieldsAreRequiredAndLimited()
    {
        var result = new UpdateProductRequestValidator().Validate(new UpdateProductRequest(new string('K', CatalogLimits.MaxCodeLength + 1), " ", "", null, true, 1));

        Assert.Equal(
            [nameof(UpdateProductRequest.Code), nameof(UpdateProductRequest.Name), nameof(UpdateProductRequest.Unit)],
            result.Errors.Select(error => error.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("0", "0", true)]
    [InlineData("1500", "12.50", true)]
    [InlineData("1500.5", null, false)]
    [InlineData(null, "12.505", false)]
    [InlineData("-1", null, false)]
    [InlineData(null, "-0.01", false)]
    public void StandardPricesFollowTheCurrencyScale(string? all, string? eur, bool valid)
    {
        static decimal? Parse(string? value) => value is null ? null : decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(valid, new UpdateStandardPricesRequestValidator().Validate(new UpdateStandardPricesRequest(Parse(all), Parse(eur), 1)).IsValid);
    }
}
