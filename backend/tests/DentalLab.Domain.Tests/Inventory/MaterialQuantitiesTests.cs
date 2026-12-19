using System.Globalization;
using DentalLab.Domain.Inventory;

namespace DentalLab.Domain.Tests.Inventory;

public sealed class MaterialQuantitiesTests
{
    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void AUnitAllowsZeroToThreeDecimals(int decimals, bool valid) =>
        Assert.Equal(valid, MaterialQuantities.IsValidDecimals(decimals));

    [Theory]
    [InlineData("0", 0, true)]
    [InlineData("5", 0, true)]
    [InlineData("5.0", 0, true)]
    [InlineData("5.5", 0, false)]
    [InlineData("2.5", 1, true)]
    [InlineData("2.55", 1, false)]
    [InlineData("12.345", 3, true)]
    [InlineData("12.3456", 3, false)]
    [InlineData("-0.001", 3, false)]
    [InlineData("999999999999999.999", 3, true)]
    [InlineData("1000000000000000", 3, false)]
    [InlineData("1", 4, false)]
    public void QuantitiesFollowTheUnitsDecimalsAndTheColumnRange(string quantity, int decimals, bool valid) =>
        Assert.Equal(valid, MaterialQuantities.IsValid(decimal.Parse(quantity, CultureInfo.InvariantCulture), decimals));

    [Fact]
    public void StoredQuantitiesArePresentedAtTheUnitsScale()
    {
        Assert.Equal("5", MaterialQuantities.AtScale(5.000m, 0).ToString(CultureInfo.InvariantCulture));
        Assert.Equal("2.5", MaterialQuantities.AtScale(2.500m, 1).ToString(CultureInfo.InvariantCulture));
        Assert.Equal("12.345", MaterialQuantities.AtScale(12.345m, 3).ToString(CultureInfo.InvariantCulture));
    }
}
