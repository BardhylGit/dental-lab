using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Application.Identity;
using DentalLab.Application.Orders;

namespace DentalLab.Application.Tests.Orders;

public sealed class OrderContractTests
{
    private static readonly Guid Product = Guid.NewGuid();

    [Fact]
    public void AValidOrderPasses() =>
        Assert.True(Validate(Create(items: [Item(quantity: 2, teeth: [11, 21])])).IsValid);

    [Theory]
    [InlineData("USD")]
    [InlineData("eur")]
    [InlineData("")]
    public void TheCurrencyIsAllOrEur(string currency) => AssertInvalid(Create(currency: currency), "currency");

    [Fact]
    public void AnOrderNeedsAtLeastOneLine() => AssertInvalid(Create(items: []), "items");

    [Fact]
    public void AtMost100Lines() => AssertInvalid(Create(items: [.. Enumerable.Range(0, 101).Select(_ => Item())]), "items");

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void QuantitiesArePositive(int quantity) => AssertInvalid(Create(items: [Item(quantity: quantity)]), "items[0].quantity");

    [Fact]
    public void TheQuantityMayDefaultFromTheTeethButNotFromNothing()
    {
        Assert.True(Validate(Create(items: [Item(quantity: null, teeth: [11, 12])])).IsValid);
        AssertInvalid(Create(items: [Item(quantity: null)]), "items[0].quantity");
    }

    [Theory]
    [InlineData(new[] { 51 })]
    [InlineData(new[] { 19 })]
    [InlineData(new[] { 11, 11 })]
    public void TeethArePermanentAndDistinct(int[] teeth) => AssertInvalid(Create(items: [Item(teeth: teeth)]), "items[0].teeth");

    [Fact]
    public void TheArchIsUpperLowerOrBoth()
    {
        Assert.True(Validate(Create(items: [Item(arch: "Both")])).IsValid);
        AssertInvalid(Create(items: [Item(arch: "upper")]), "items[0].arch");
    }

    [Fact]
    public void ManualPricesAreNotNegativeAndLineIdsAreNotSentOnCreation()
    {
        AssertInvalid(Create(items: [Item(unitPrice: -1m)]), "items[0].unitPrice");
        AssertInvalid(Create(items: [Item() with { Id = Guid.NewGuid() }]), "items[0].id");
    }

    [Fact]
    public void TheDueDateIsNotBeforeTheReceivedDate() =>
        AssertInvalid(Create() with { ReceivedDate = new DateOnly(2026, 12, 10), DueDate = new DateOnly(2026, 12, 9) }, "dueDate");

    [Fact]
    public void AssigneesAreDistinct()
    {
        var user = Guid.NewGuid();
        AssertInvalid(Create() with { AssigneeIds = [user, user] }, "assigneeIds");
    }

    [Fact]
    public void MessagesNeverEchoThePatientReference()
    {
        var reference = "PACIENT-" + new string('X', 120);

        var result = Validate(Create() with { PatientReference = reference });

        var error = Assert.Single(result.Errors);
        Assert.Equal("PatientReference", error.PropertyName);
        Assert.DoesNotContain("PACIENT", error.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplacedLinesAreListedOnce()
    {
        var id = Guid.NewGuid();
        var validator = new ReplaceOrderItemsRequestValidator();

        Assert.True(validator.Validate(new ReplaceOrderItemsRequest([Item() with { Id = id }, Item()], 1)).IsValid);
        Assert.False(validator.Validate(new ReplaceOrderItemsRequest([Item() with { Id = id }, Item() with { Id = id }], 1)).IsValid);
    }

    [Fact]
    public void TheListStatusFilterIsAKnownStatus()
    {
        var validator = new OrderListFilterValidator();

        Assert.True(validator.Validate(new OrderListFilter { Status = "Pending" }).IsValid);
        Assert.False(validator.Validate(new OrderListFilter { Status = "pending" }).IsValid);
    }

    [Theory]
    [InlineData(AuditActions.OrderCreated)]
    [InlineData(AuditActions.OrderItemsUpdated)]
    public void OrderAmountsInTheAuditNeedPricesView(string action) =>
        Assert.Equal(Permissions.PricesView, AuditValueProtection.RequiredPermission(action));

    [Fact]
    public void OrderDetailsAndAssignmentsAreNotPriceEvents()
    {
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.OrderUpdated));
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.OrderAssignmentsUpdated));
    }

    [Fact]
    public void ACreatedOrderShowsOnlyItsTotalAsChangedWithoutPricesView()
    {
        const string changes = """{"number":"ORD-2026-00001","customerId":"c1","currency":"EUR","itemCount":2,"assigneeCount":1,"total":731.58}""";

        var redacted = JsonDocument.Parse(AuditValueProtection.ForCaller(AuditActions.OrderCreated, changes, _ => false)!).RootElement;

        Assert.Equal("ORD-2026-00001", redacted.GetProperty("number").GetString());
        Assert.Equal(2, redacted.GetProperty("itemCount").GetInt32());
        Assert.True(redacted.GetProperty("totalChanged").GetBoolean());
        Assert.False(redacted.TryGetProperty("total", out _));
    }

    // ---- Lifecycle (T16) --------------------------------------------------------------------------

    [Theory]
    [InlineData("InProgress", true)]
    [InlineData("Cancelled", true)]
    [InlineData("inprogress", false)]
    [InlineData("Archived", false)]
    [InlineData("", false)]
    public void TheTargetStatusIsAKnownStatus(string status, bool valid)
    {
        var result = new ChangeOrderStatusRequestValidator().Validate(new ChangeOrderStatusRequest(status, 1));

        Assert.Equal(valid, result.IsValid);
        if (!valid)
        {
            Assert.Equal("Status", Assert.Single(result.Errors).PropertyName);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    [InlineData(null)]
    public void AReasonIsRequired(string? reason) =>
        Assert.Equal("Reason", Assert.Single(new OrderReasonRequestValidator().Validate(new OrderReasonRequest(reason!, 1)).Errors).PropertyName);

    [Fact]
    public void AReasonHasAtMost500CharactersAndIsNeverEchoed()
    {
        var validator = new OrderReasonRequestValidator();

        Assert.True(validator.Validate(new OrderReasonRequest("  " + new string('a', 500) + "  ", 1)).IsValid);
        var error = Assert.Single(validator.Validate(new OrderReasonRequest("ARSYE-" + new string('b', 500), 1)).Errors);
        Assert.DoesNotContain("ARSYE", error.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void LifecycleEventsAreAuditedWithoutPriceProtection()
    {
        Assert.Contains(AuditActions.OrderStatusChanged, AuditActions.All);
        Assert.Contains(AuditActions.OrderCancelled, AuditActions.All);
        Assert.Contains(AuditActions.OrderReopened, AuditActions.All);
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.OrderStatusChanged));
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.OrderCancelled));
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.OrderReopened));
    }

    private static FluentValidation.Results.ValidationResult Validate(CreateOrderRequest request) => new CreateOrderRequestValidator().Validate(request);

    private static void AssertInvalid(CreateOrderRequest request, string field)
    {
        var result = Validate(request);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => string.Equals(error.PropertyName, field, StringComparison.OrdinalIgnoreCase));
    }

    private static CreateOrderRequest Create(string currency = "ALL", IReadOnlyList<OrderItemRequest>? items = null) =>
        new(Guid.NewGuid(), null, currency, null, null, null, null, items ?? [Item()], null);

    private static OrderItemRequest Item(int? quantity = 1, int[]? teeth = null, string? arch = null, decimal? unitPrice = null) =>
        new(null, Product, quantity, teeth, arch, null, unitPrice);
}
