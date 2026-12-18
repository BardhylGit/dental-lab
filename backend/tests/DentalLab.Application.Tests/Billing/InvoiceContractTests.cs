using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Application.Billing;
using DentalLab.Application.Identity;

namespace DentalLab.Application.Tests.Billing;

public sealed class InvoiceContractTests
{
    private static readonly Guid Product = Guid.NewGuid();

    [Fact]
    public void AValidDirectInvoicePasses() =>
        Assert.True(Validate(Create(items: [Item(quantity: 2)])).IsValid);

    [Theory]
    [InlineData("USD")]
    [InlineData("eur")]
    [InlineData("")]
    public void TheCurrencyIsAllOrEur(string currency) => AssertInvalid(Create(currency: currency), "currency");

    [Fact]
    public void ADirectInvoiceHasOneTo100Lines()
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
        var validator = new ReplaceInvoiceItemsRequestValidator();

        Assert.True(validator.Validate(new ReplaceInvoiceItemsRequest([Item() with { Id = id }, Item()], 1)).IsValid);
        Assert.False(validator.Validate(new ReplaceInvoiceItemsRequest([Item() with { Id = id }, Item() with { Id = id }], 1)).IsValid);
        Assert.False(validator.Validate(new ReplaceInvoiceItemsRequest([], 1)).IsValid);
    }

    [Fact]
    public void AnOrderInvoiceSelectsOneTo50DistinctOrders()
    {
        var create = new CreateInvoiceFromOrdersRequestValidator();
        var replace = new ReplaceInvoiceOrdersRequestValidator();
        var id = Guid.NewGuid();

        Assert.True(create.Validate(new CreateInvoiceFromOrdersRequest([id], null)).IsValid);
        Assert.True(create.Validate(new CreateInvoiceFromOrdersRequest([.. Enumerable.Range(0, InvoiceLimits.MaxOrders).Select(_ => Guid.NewGuid())], null)).IsValid);
        Assert.False(create.Validate(new CreateInvoiceFromOrdersRequest([], null)).IsValid);
        Assert.False(create.Validate(new CreateInvoiceFromOrdersRequest([.. Enumerable.Range(0, InvoiceLimits.MaxOrders + 1).Select(_ => Guid.NewGuid())], null)).IsValid);
        Assert.False(create.Validate(new CreateInvoiceFromOrdersRequest([id, id], null)).IsValid);
        Assert.False(create.Validate(new CreateInvoiceFromOrdersRequest([Guid.Empty], null)).IsValid);
        Assert.False(create.Validate(new CreateInvoiceFromOrdersRequest([id], new string('n', 2001))).IsValid);
        Assert.True(replace.Validate(new ReplaceInvoiceOrdersRequest([id], 1)).IsValid);
        Assert.False(replace.Validate(new ReplaceInvoiceOrdersRequest([id, id], 1)).IsValid);
    }

    [Fact]
    public void ListFiltersUseKnownValuesAndAnOrderedDateRange()
    {
        var validator = new InvoiceListFilterValidator();

        Assert.True(validator.Validate(new InvoiceListFilter { Status = "Issued", Currency = "EUR", Kind = "Orders" }).IsValid);
        Assert.False(validator.Validate(new InvoiceListFilter { Status = "Paid" }).IsValid);
        Assert.False(validator.Validate(new InvoiceListFilter { Kind = "Consolidated" }).IsValid);
        Assert.False(validator.Validate(new InvoiceListFilter { Currency = "USD" }).IsValid);
        Assert.False(validator.Validate(new InvoiceListFilter { IssueDateFrom = new DateOnly(2027, 1, 2), IssueDateTo = new DateOnly(2027, 1, 1) }).IsValid);
        Assert.True(new EligibleOrderFilterValidator().Validate(new EligibleOrderFilter { Currency = "ALL", Search = "ORD-" }).IsValid);
        Assert.False(new EligibleOrderFilterValidator().Validate(new EligibleOrderFilter { Currency = "USD" }).IsValid);
    }

    [Theory]
    [InlineData(AuditActions.InvoiceCreated)]
    [InlineData(AuditActions.InvoiceItemsUpdated)]
    [InlineData(AuditActions.InvoiceOrdersUpdated)]
    [InlineData(AuditActions.InvoiceIssued)]
    public void InvoiceAmountsInTheAuditNeedPricesView(string action)
    {
        Assert.Contains(action, AuditActions.All);
        Assert.Equal(Permissions.PricesView, AuditValueProtection.RequiredPermission(action));
    }

    [Fact]
    public void DetailEditsAndCancellationAreNotPriceEvents()
    {
        Assert.Contains(AuditActions.InvoiceUpdated, AuditActions.All);
        Assert.Contains(AuditActions.InvoiceCancelled, AuditActions.All);
        Assert.Equal("invoice.cancelled", AuditActions.InvoiceCancelled);
        Assert.Contains(AuditEntityTypes.Invoice, AuditEntityTypes.All);
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.InvoiceUpdated));
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.InvoiceCancelled));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void CancellingNeedsAReason(string? reason) =>
        Assert.Equal("Reason", Assert.Single(new CancelInvoiceRequestValidator().Validate(new CancelInvoiceRequest(reason!, 1)).Errors).PropertyName);

    [Fact]
    public void TheCancellationReasonIsAtMost500CharactersAfterTrimming()
    {
        var validator = new CancelInvoiceRequestValidator();

        Assert.True(validator.Validate(new CancelInvoiceRequest("  " + new string('a', 500) + "  ", 1)).IsValid);
        Assert.False(validator.Validate(new CancelInvoiceRequest(new string('a', 501), 1)).IsValid);
        Assert.DoesNotContain("aaaa", Assert.Single(validator.Validate(new CancelInvoiceRequest(new string('a', 501), 1)).Errors).ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void AnIssuedInvoiceShowsItsNumberAndOrdersButNotItsTotalWithoutPricesView()
    {
        const string changes = """{"number":"INV-2026-00001","status":{"from":"Draft","to":"Issued"},"kind":"Orders","customerId":"c1","currency":"ALL","issueDate":"2026-12-18","itemCount":3,"total":83355,"orderCount":2,"orderNumbers":"ORD-2026-00001, ORD-2026-00002"}""";

        var redacted = JsonDocument.Parse(AuditValueProtection.ForCaller(AuditActions.InvoiceIssued, changes, _ => false)!).RootElement;

        Assert.Equal("INV-2026-00001", redacted.GetProperty("number").GetString());
        Assert.Equal("Orders", redacted.GetProperty("kind").GetString());
        Assert.Equal(2, redacted.GetProperty("orderCount").GetInt32());
        Assert.Equal("ORD-2026-00001, ORD-2026-00002", redacted.GetProperty("orderNumbers").GetString());
        Assert.True(redacted.GetProperty("totalChanged").GetBoolean());
        Assert.False(redacted.TryGetProperty("total", out _));
        Assert.DoesNotContain("83355", redacted.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheIssuePermissionIsInvoicesCreate()
    {
        // No Invoices.Issue permission: creating includes issuing (catalog label "Krijo dhe lësho fatura").
        Assert.Contains(Permissions.InvoicesView, Permissions.All);
        Assert.Contains(Permissions.InvoicesCreate, Permissions.All);
        Assert.Contains(Permissions.InvoicesCancel, Permissions.All);
        Assert.DoesNotContain("Invoices.Issue", Permissions.All);
    }

    private static FluentValidation.Results.ValidationResult Validate(CreateInvoiceRequest request) => new CreateInvoiceRequestValidator().Validate(request);

    private static void AssertInvalid(CreateInvoiceRequest request, string field)
    {
        var result = Validate(request);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => string.Equals(error.PropertyName, field, StringComparison.OrdinalIgnoreCase));
    }

    private static CreateInvoiceRequest Create(string currency = "ALL", IReadOnlyList<InvoiceItemRequest>? items = null) =>
        new(Guid.NewGuid(), null, currency, null, null, items ?? [Item()]);

    private static InvoiceItemRequest Item(int quantity = 1, decimal? unitPrice = null) =>
        new(null, Product, quantity, unitPrice);
}
