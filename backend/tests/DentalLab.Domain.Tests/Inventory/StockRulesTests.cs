using System.Globalization;
using DentalLab.Domain.Inventory;

namespace DentalLab.Domain.Tests.Inventory;

public sealed class StockRulesTests
{
    private static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    [Fact]
    public void TheMovementTypesAreFixed()
    {
        Assert.Equal(["StockIn", "StockOut", "Adjustment"], InventoryMovementTypes.All);
        Assert.True(InventoryMovementTypes.IsKnown("Adjustment"));
        Assert.False(InventoryMovementTypes.IsKnown("stockin"));
        Assert.False(InventoryMovementTypes.IsKnown("Transfer"));
        Assert.False(InventoryMovementTypes.IsKnown(null));
    }

    [Theory]
    [InlineData("StockIn", "1", true)]
    [InlineData("StockIn", "0.001", true)]
    [InlineData("StockIn", "0", false)]
    [InlineData("StockIn", "-1", false)]
    [InlineData("StockOut", "2.5", true)]
    [InlineData("StockOut", "0", false)]
    [InlineData("StockOut", "-2.5", false)]
    [InlineData("Adjustment", "-0.001", true)]
    [InlineData("Adjustment", "3", true)]
    [InlineData("Adjustment", "0", false)]
    [InlineData("Transfer", "1", false)]
    [InlineData("StockIn", "999999999999999.999", true)]
    [InlineData("StockIn", "1000000000000000", false)]
    [InlineData("Adjustment", "-1000000000000000", false)]
    public void EnteredQuantitiesFollowTheType(string type, string quantity, bool valid) =>
        Assert.Equal(valid, StockRules.IsValidEnteredQuantity(type, D(quantity)));

    [Theory]
    [InlineData("StockIn", "2.5", "2.5")]
    [InlineData("StockOut", "2.5", "-2.5")]
    [InlineData("Adjustment", "-1.25", "-1.25")]
    [InlineData("Adjustment", "1.25", "1.25")]
    public void OnlyStockOutIsStoredNegative(string type, string entered, string stored) =>
        Assert.Equal(D(stored), StockRules.LedgerQuantity(type, D(entered)));

    [Fact]
    public void LedgerQuantitiesKeepTheirExactDecimals()
    {
        var stored = StockRules.LedgerQuantity(InventoryMovementTypes.StockOut, D("0.125"));
        Assert.Equal("-0.125", stored.ToString(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("-0.001", true)]
    [InlineData("-5", true)]
    [InlineData("0.001", false)]
    [InlineData("5", false)]
    public void InactiveMaterialsAndBatchesAcceptOnlyReductions(string ledgerQuantity, bool allowed) =>
        Assert.Equal(allowed, StockRules.AllowedWhenInactive(D(ledgerQuantity)));

    [Theory]
    [InlineData("0", true)]
    [InlineData("0.001", true)]
    [InlineData("-0.001", false)]
    public void StockIsNeverNegative(string balance, bool allowed) =>
        Assert.Equal(allowed, StockRules.IsAllowedBalance(D(balance)));

    [Theory]
    [InlineData("4.999", "5", true)]
    [InlineData("5", "5", false)]
    [InlineData("5.000", "5", false)]
    [InlineData("0", "0", false)]
    [InlineData("0", null, false)]
    public void BelowMinimumIsStrictlyLessThanAGivenMinimum(string balance, string? minimum, bool below) =>
        Assert.Equal(below, StockRules.IsBelowMinimum(D(balance), minimum is null ? null : D(minimum)));
}
