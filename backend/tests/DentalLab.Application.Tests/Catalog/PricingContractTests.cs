using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Application.Catalog;
using DentalLab.Application.Identity;

namespace DentalLab.Application.Tests.Catalog;

public sealed class PricingContractTests
{
    private static readonly Func<string, bool> Nothing = _ => false;
    private static readonly Func<string, bool> PricesView = permission => permission == Permissions.PricesView;

    [Theory]
    [InlineData("ALL", "0", true)]
    [InlineData("ALL", "12000", true)]
    [InlineData("EUR", "12.50", true)]
    [InlineData("ALL", "12000.5", false)]
    [InlineData("EUR", "12.505", false)]
    [InlineData("EUR", "-1", false)]
    [InlineData("USD", "1", false)]
    [InlineData("eur", "1", false)]
    public void CustomerPricesFollowTheCurrencyAndItsScale(string currency, string amount, bool valid) =>
        Assert.Equal(valid, new CreateCustomerPriceRequestValidator()
            .Validate(new CreateCustomerPriceRequest(Guid.NewGuid(), currency, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture))).IsValid);

    [Theory]
    [InlineData(AuditActions.ProductPricesUpdated)]
    [InlineData(AuditActions.CustomerPriceCreated)]
    [InlineData(AuditActions.CustomerPriceUpdated)]
    [InlineData(AuditActions.CustomerPriceDeleted)]
    public void PriceEventsNeedPricesView(string action) =>
        Assert.Equal(Permissions.PricesView, AuditValueProtection.RequiredPermission(action));

    [Fact]
    public void OtherEventsAreUnchanged()
    {
        const string changes = """{"code":{"from":"A","to":"B"}}""";

        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.ProductUpdated));
        Assert.Equal(changes, AuditValueProtection.ForCaller(AuditActions.ProductUpdated, changes, Nothing));
    }

    [Fact]
    public void AmountsAreHiddenWithoutPricesViewButTheEventStaysVisible()
    {
        const string changes = """{"customerId":"c1","productId":"p1","productCode":"KZ-01","currency":"ALL","amount":{"from":48213,"to":46871}}""";

        var redacted = AuditValueProtection.ForCaller(AuditActions.CustomerPriceUpdated, changes, Nothing)!;

        Assert.DoesNotContain("48213", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("46871", redacted, StringComparison.Ordinal);
        var json = JsonDocument.Parse(redacted).RootElement;
        Assert.Equal("KZ-01", json.GetProperty("productCode").GetString());
        Assert.Equal("ALL", json.GetProperty("currency").GetString());
        Assert.True(json.GetProperty("amountChanged").GetBoolean());
        Assert.Equal(changes, AuditValueProtection.ForCaller(AuditActions.CustomerPriceUpdated, changes, PricesView));
    }

    [Fact]
    public void StandardPriceChangesKeepOnlyWhichCurrencyChanged()
    {
        const string changes = """{"ALL":{"from":null,"to":15000},"EUR":{"from":1.5,"to":0}}""";

        Assert.Equal("""{"ALLChanged":true,"EURChanged":true}""", AuditValueProtection.ForCaller(AuditActions.ProductPricesUpdated, changes, Nothing));
    }

    [Fact]
    public void UnknownOrNestedFieldsAreHiddenByDefault()
    {
        // A visible field name holding an object (not a plain value) is hidden too.
        const string changes = """{"currency":{"from":"ALL","to":"EUR"},"total":99}""";

        Assert.Equal("""{"currencyChanged":true,"totalChanged":true}""", AuditValueProtection.ForCaller(AuditActions.CustomerPriceUpdated, changes, Nothing));
    }
}
