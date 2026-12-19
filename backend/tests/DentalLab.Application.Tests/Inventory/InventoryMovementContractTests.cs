using System.Globalization;
using DentalLab.Application.Audit;
using DentalLab.Application.Inventory;

namespace DentalLab.Application.Tests.Inventory;

public sealed class InventoryMovementContractTests
{
    private static readonly Guid MaterialId = Guid.NewGuid();

    private static RecordMovementRequest Movement(string type = "StockIn", string quantity = "1", string? reason = null, Guid? orderId = null, Guid? batchId = null, DateOnly? date = null) =>
        new(type, MaterialId, batchId, decimal.Parse(quantity, CultureInfo.InvariantCulture), date, orderId, reason);

    private static string[] Errors(RecordMovementRequest request) =>
        [.. new RecordMovementRequestValidator().Validate(request).Errors.Select(error => error.PropertyName).Distinct().Order(StringComparer.Ordinal)];

    [Fact]
    public void ValidMovementsPass()
    {
        Assert.Empty(Errors(Movement()));
        Assert.Empty(Errors(Movement("StockOut", "0.125", orderId: Guid.NewGuid(), batchId: Guid.NewGuid(), reason: "Rast 12")));
        Assert.Empty(Errors(Movement("Adjustment", "-2.5", reason: "Numërim")));
        Assert.Empty(Errors(Movement(date: new DateOnly(2000, 1, 1))));
    }

    [Theory]
    [InlineData("Transfer", "1", "Type")]
    [InlineData("stockin", "1", "Type")]
    [InlineData("StockIn", "0", "Quantity")]
    [InlineData("StockIn", "-1", "Quantity")]
    [InlineData("StockOut", "-1", "Quantity")]
    [InlineData("StockIn", "0.0001", "Quantity")]
    [InlineData("StockIn", "1000000000000000", "Quantity")]
    public void TypeAndQuantityAreChecked(string type, string quantity, string field) =>
        Assert.Contains(field, Errors(Movement(type, quantity)));

    [Fact]
    public void AnAdjustmentIsSignedNonZeroAndNeedsAReason()
    {
        Assert.Equal(["Quantity"], Errors(Movement("Adjustment", "0", reason: "x")));
        Assert.Equal(["Reason"], Errors(Movement("Adjustment", "1")));
        Assert.Equal(["Reason"], Errors(Movement("Adjustment", "1", reason: "   ")));
    }

    [Fact]
    public void ReasonsAreNotBlankAndLimited()
    {
        Assert.Equal(["Reason"], Errors(Movement(reason: " ")));
        Assert.Equal(["Reason"], Errors(Movement(reason: new string('r', InventoryMovementLimits.MaxReasonLength + 1))));
        Assert.Empty(Errors(Movement(reason: new string('r', InventoryMovementLimits.MaxReasonLength))));
    }

    [Theory]
    [InlineData("StockIn")]
    [InlineData("Adjustment")]
    public void OnlyAStockOutReferencesAnOrder(string type) =>
        Assert.Contains("OrderId", Errors(Movement(type, "1", reason: "x", orderId: Guid.NewGuid())));

    [Fact]
    public void EmptyIdsAndAncientDatesAreRejected()
    {
        Assert.Equal(["MaterialId"], Errors(Movement() with { MaterialId = Guid.Empty }));
        Assert.Equal(["BatchId"], Errors(Movement(batchId: Guid.Empty)));
        Assert.Equal(["OrderId"], Errors(Movement("StockOut", "1", orderId: Guid.Empty)));
        Assert.Equal(["MovementDate"], Errors(Movement(date: new DateOnly(1999, 12, 31))));
    }

    [Fact]
    public void ListFiltersAreChecked()
    {
        Assert.True(new MovementListFilterValidator().Validate(new MovementListFilter { Type = "StockOut", DateFrom = new DateOnly(2026, 1, 1), DateTo = new DateOnly(2026, 1, 1) }).IsValid);
        Assert.False(new MovementListFilterValidator().Validate(new MovementListFilter { Type = "Transfer" }).IsValid);
        Assert.False(new MovementListFilterValidator().Validate(new MovementListFilter { DateFrom = new DateOnly(2026, 1, 2), DateTo = new DateOnly(2026, 1, 1) }).IsValid);
        Assert.False(new StockListFilterValidator().Validate(new StockListFilter { Search = new string('s', InventoryLimits.MaxSearchLength + 1) }).IsValid);
    }

    [Fact]
    public void TheMovementAuditActionCarriesNoProtectedValue()
    {
        Assert.Contains(AuditActions.InventoryMovementRecorded, AuditActions.All);
        Assert.Contains(AuditEntityTypes.InventoryMovement, AuditEntityTypes.All);
        Assert.Equal("inventory_movement.recorded", AuditActions.InventoryMovementRecorded);
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.InventoryMovementRecorded));
    }
}
