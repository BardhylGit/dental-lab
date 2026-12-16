using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Application.Identity;
using DentalLab.Application.Quotations;

namespace DentalLab.Application.Tests.Quotations;

public sealed class QuotationContractTests
{
    private static readonly Guid Product = Guid.NewGuid();

    [Fact]
    public void AValidDirectQuotationPasses() =>
        Assert.True(Validate(Create(items: [Item(quantity: 2)])).IsValid);

    [Theory]
    [InlineData("USD")]
    [InlineData("eur")]
    [InlineData("")]
    public void TheCurrencyIsAllOrEur(string currency) => AssertInvalid(Create(currency: currency), "currency");

    [Fact]
    public void AQuotationHasOneTo100Lines()
    {
        AssertInvalid(Create(items: []), "items");
        AssertInvalid(Create(items: [.. Enumerable.Range(0, 101).Select(_ => Item())]), "items");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void QuantitiesArePositiveIntegers(int quantity) => AssertInvalid(Create(items: [Item(quantity: quantity)]), "items[0].quantity");

    [Fact]
    public void ManualPricesAreNotNegativeAndLineIdsAreNotSentOnCreation()
    {
        Assert.True(Validate(Create(items: [Item(unitPrice: 0m)])).IsValid); // an explicit zero is a price
        AssertInvalid(Create(items: [Item(unitPrice: -1m)]), "items[0].unitPrice");
        AssertInvalid(Create(items: [Item() with { Id = Guid.NewGuid() }]), "items[0].id");
    }

    [Fact]
    public void MessagesNeverEchoThePatientReference()
    {
        var result = Validate(Create() with { PatientReference = "PACIENT-" + new string('X', 120) });

        var error = Assert.Single(result.Errors);
        Assert.DoesNotContain("PACIENT", error.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplacedLinesAreListedOnce()
    {
        var id = Guid.NewGuid();
        var validator = new ReplaceQuotationItemsRequestValidator();

        Assert.True(validator.Validate(new ReplaceQuotationItemsRequest([Item() with { Id = id }, Item()], 1)).IsValid);
        Assert.False(validator.Validate(new ReplaceQuotationItemsRequest([Item() with { Id = id }, Item() with { Id = id }], 1)).IsValid);
    }

    [Fact]
    public void AQuotationFromAnOrderNamesTheOrder()
    {
        var validator = new CreateQuotationFromOrderRequestValidator();

        Assert.True(validator.Validate(new CreateQuotationFromOrderRequest(Guid.NewGuid(), null, null)).IsValid);
        Assert.False(validator.Validate(new CreateQuotationFromOrderRequest(Guid.Empty, null, null)).IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void CancellingNeedsAReason(string? reason) =>
        Assert.Equal("Reason", Assert.Single(new QuotationReasonRequestValidator().Validate(new QuotationReasonRequest(reason!, 1)).Errors).PropertyName);

    [Fact]
    public void ListFiltersUseKnownValuesAndAnOrderedDateRange()
    {
        var validator = new QuotationListFilterValidator();

        Assert.True(validator.Validate(new QuotationListFilter { Status = "Issued", Currency = "EUR" }).IsValid);
        Assert.False(validator.Validate(new QuotationListFilter { Status = "Accepted" }).IsValid);
        Assert.False(validator.Validate(new QuotationListFilter { Currency = "USD" }).IsValid);
        Assert.False(validator.Validate(new QuotationListFilter { IssueDateFrom = new DateOnly(2027, 1, 2), IssueDateTo = new DateOnly(2027, 1, 1) }).IsValid);
    }

    [Theory]
    [InlineData(AuditActions.QuotationCreated)]
    [InlineData(AuditActions.QuotationItemsUpdated)]
    [InlineData(AuditActions.QuotationIssued)]
    public void QuotationAmountsInTheAuditNeedPricesView(string action)
    {
        Assert.Contains(action, AuditActions.All);
        Assert.Equal(Permissions.PricesView, AuditValueProtection.RequiredPermission(action));
    }

    [Fact]
    public void DetailEditsAndCancellationAreNotPriceEvents()
    {
        Assert.Contains(AuditActions.QuotationUpdated, AuditActions.All);
        Assert.Contains(AuditActions.QuotationCancelled, AuditActions.All);
        Assert.Contains(AuditEntityTypes.Quotation, AuditEntityTypes.All);
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.QuotationUpdated));
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.QuotationCancelled));
    }

    [Fact]
    public void AnIssuedQuotationShowsItsNumberButNotItsTotalWithoutPricesView()
    {
        const string changes = """{"number":"QUO-2026-00001","status":{"from":"Draft","to":"Issued"},"customerId":"c1","currency":"ALL","issueDate":"2026-12-15","itemCount":2,"total":83355}""";

        var redacted = JsonDocument.Parse(AuditValueProtection.ForCaller(AuditActions.QuotationIssued, changes, _ => false)!).RootElement;

        Assert.Equal("QUO-2026-00001", redacted.GetProperty("number").GetString());
        Assert.Equal("2026-12-15", redacted.GetProperty("issueDate").GetString());
        Assert.True(redacted.GetProperty("totalChanged").GetBoolean());
        Assert.False(redacted.TryGetProperty("total", out _));
    }

    [Fact]
    public void TheConversionIsAuditedWithoutAmountsAndTheConvertedOrderKeepsItsSourceVisible()
    {
        Assert.Contains(AuditActions.QuotationConverted, AuditActions.All);
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.QuotationConverted));

        const string changes = """{"number":"ORD-2026-00001","customerId":"c1","currency":"ALL","itemCount":1,"assigneeCount":0,"total":39517,"sourceQuotationId":"q1","sourceQuotationNumber":"QUO-2026-00001"}""";
        var redacted = JsonDocument.Parse(AuditValueProtection.ForCaller(AuditActions.OrderCreated, changes, _ => false)!).RootElement;

        Assert.Equal("QUO-2026-00001", redacted.GetProperty("sourceQuotationNumber").GetString());
        Assert.Equal("q1", redacted.GetProperty("sourceQuotationId").GetString());
        Assert.True(redacted.GetProperty("totalChanged").GetBoolean());
        Assert.False(redacted.TryGetProperty("total", out _));
    }

    private static FluentValidation.Results.ValidationResult Validate(CreateQuotationRequest request) => new CreateQuotationRequestValidator().Validate(request);

    private static void AssertInvalid(CreateQuotationRequest request, string field)
    {
        var result = Validate(request);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => string.Equals(error.PropertyName, field, StringComparison.OrdinalIgnoreCase));
    }

    private static CreateQuotationRequest Create(string currency = "ALL", IReadOnlyList<QuotationItemRequest>? items = null) =>
        new(Guid.NewGuid(), null, currency, null, null, null, items ?? [Item()]);

    private static QuotationItemRequest Item(int? quantity = 1, decimal? unitPrice = null) =>
        new(null, Product, quantity, null, null, null, unitPrice);
}
