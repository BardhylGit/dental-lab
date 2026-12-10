using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using DentalLab.Domain.Orders;

namespace DentalLab.Domain.Tests.Orders;

public sealed class OrderRulesTests
{
    // ---- Money (D007) ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("ALL", 3, "15000", "45000")]
    [InlineData("ALL", 1, "0", "0")]
    [InlineData("EUR", 3, "12.35", "37.05")]
    [InlineData("EUR", 7, "0.01", "0.07")]
    [InlineData("EUR", 2, "9999999.99", "19999999.98")]
    public void LineTotalIsQuantityTimesUnitPriceAtTheCurrencyScale(string currency, int quantity, string unitPrice, string expected) =>
        Assert.Equal(Parse(expected), Money.LineTotal(currency, quantity, Parse(unitPrice)));

    [Fact]
    public void TheTotalIsTheSumOfTheRoundedLines() =>
        Assert.Equal(50.10m, Money.Total([12.35m, 37.05m, 0.70m]));

    [Fact]
    public void AnEmptyDocumentTotalsZero() => Assert.Equal(0m, Money.Total([]));

    [Theory]
    [InlineData("ALL", 0, "1")]
    [InlineData("ALL", -1, "1")]
    [InlineData("ALL", 1, "1.5")]
    [InlineData("EUR", 1, "1.005")]
    [InlineData("EUR", 1, "-0.01")]
    [InlineData("USD", 1, "1")]
    public void InvalidLinesAreRejected(string currency, int quantity, string unitPrice) =>
        Assert.ThrowsAny<ArgumentException>(() => Money.LineTotal(currency, quantity, Parse(unitPrice)));

    [Fact]
    public void AmountsBeyondTheMoneyColumnAreNotStorable()
    {
        var line = Money.LineTotal(Currencies.All, int.MaxValue, 9_999_999_999_999_999m);

        Assert.False(Money.IsStorable(line));
        Assert.True(Money.IsStorable(Currencies.MaxAmount));
        Assert.True(Money.IsStorable(0m));
        Assert.False(Money.IsStorable(-0.01m));
    }

    // ---- FDI teeth and arches (D004) ----------------------------------------------------------------

    [Fact]
    public void ThereAre32PermanentTeeth()
    {
        Assert.Equal(32, FdiTeeth.Permanent.Count);
        Assert.Equal(11, FdiTeeth.Permanent[0]);
        Assert.Equal(48, FdiTeeth.Permanent[^1]);
    }

    [Theory]
    [InlineData(11, true)]
    [InlineData(18, true)]
    [InlineData(28, true)]
    [InlineData(36, true)]
    [InlineData(48, true)]
    [InlineData(10, false)]
    [InlineData(19, false)]
    [InlineData(51, false)]
    [InlineData(85, false)]
    [InlineData(0, false)]
    [InlineData(-11, false)]
    public void OnlyPermanentFdiTeethAreAccepted(int tooth, bool valid) => Assert.Equal(valid, FdiTeeth.IsPermanent(tooth));

    [Fact]
    public void TeethMustBeDistinct()
    {
        Assert.True(FdiTeeth.AreValid([11, 21]));
        Assert.True(FdiTeeth.AreValid(null));
        Assert.False(FdiTeeth.AreValid([11, 11]));
        Assert.Equal([11, 21, 36], FdiTeeth.Normalize([36, 11, 21]));
        Assert.Empty(FdiTeeth.Normalize(null));
    }

    [Fact]
    public void ArchesAndStatusesAreClosedLists()
    {
        Assert.Equal(["Upper", "Lower", "Both"], DentalArches.All);
        Assert.False(DentalArches.IsDefined("upper"));
        Assert.Equal(["Pending", "InProgress", "Ready", "Delivered", "Cancelled"], OrderStatuses.All);
        Assert.Equal(OrderStatuses.Pending, OrderStatuses.Initial);
    }

    // ---- Document numbers (D014) --------------------------------------------------------------------

    [Theory]
    [InlineData("ORD", 2026, 1, "ORD-2026-00001")]
    [InlineData("QUO", 2027, 42, "QUO-2027-00042")]
    [InlineData("INV", 2026, 99999, "INV-2026-99999")]
    [InlineData("ORD", 2026, 100000, "ORD-2026-100000")]
    public void NumbersArePrefixYearAndAFiveDigitSequence(string type, int year, long sequence, string expected) =>
        Assert.Equal(expected, DocumentNumbers.Format(type, year, sequence));

    [Fact]
    public void InvalidNumberPartsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => DocumentNumbers.Format("POR", 2026, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentNumbers.Format("ORD", 1999, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentNumbers.Format("ORD", 2026, 0));
    }

    private static decimal Parse(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
