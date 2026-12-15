using DentalLab.Application.Documents;
using DentalLab.Domain.Common;

namespace DentalLab.Application.Tests.Documents;

/// <summary>The snapshot consistency rules and printed formats of quotation and invoice PDFs (T19, D007, D015).</summary>
public sealed class DocumentSnapshotRulesTests
{
    [Theory]
    [InlineData("0", "ALL", "0 ALL")]
    [InlineData("950", "ALL", "950 ALL")]
    [InlineData("12500", "ALL", "12 500 ALL")]
    [InlineData("1234567", "ALL", "1 234 567 ALL")]
    [InlineData("0", "EUR", "0,00 EUR")]
    [InlineData("0.5", "EUR", "0,50 EUR")]
    [InlineData("1234.5", "EUR", "1 234,50 EUR")]
    [InlineData("1000000.01", "EUR", "1 000 000,01 EUR")]
    [InlineData("9999999999999999.99", "EUR", "9 999 999 999 999 999,99 EUR")]
    public void AmountsArePrintedAtTheCurrencyScaleWithTheirCurrency(string amount, string currency, string expected) =>
        Assert.Equal(expected, DocumentSnapshotRules.FormatAmount(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), currency));

    [Fact]
    public void DatesArePrintedDayMonthYear() =>
        Assert.Equal("05.01.2027", DocumentSnapshotRules.FormatDate(new DateOnly(2027, 1, 5)));

    [Fact]
    public void AConsistentSnapshotIsAccepted()
    {
        DocumentSnapshotRules.Validate(Valid());
        DocumentSnapshotRules.Validate(Valid() with { DocumentType = "INV", Number = "INV-2026-00001", ValidUntil = null, Currency = "EUR", Lines = [Line("EUR", 3, 10.25m)], Total = 30.75m });
        DocumentSnapshotRules.Validate(Valid() with { Lines = [Line("ALL", 1, 0m)], Total = 0m }); // a zero price is a real value
    }

    public static TheoryData<string, DocumentSnapshot> Invalid => new()
    {
        { "document_type", Valid() with { DocumentType = "ORD" } },
        { "number", Valid() with { Number = "INV-2026-00001" } },
        { "number", Valid() with { Number = "QUO-26-1" } },
        { "currency", Valid() with { Currency = "USD" } },
        { "laboratory", Valid() with { Laboratory = Valid().Laboratory with { Name = " " } } },
        { "customer", Valid() with { Customer = Valid().Customer with { Name = "" } } },
        { "valid_until", Valid() with { DocumentType = "INV", Number = "INV-2026-00001" } },
        { "bank_account", Valid() with { Laboratory = Valid().Laboratory with { BankAccount = new BankAccountSnapshot("Banka", " ", null) } } },
        { "logo", Valid() with { Laboratory = Valid().Laboratory with { Logo = new LogoReference("a.png", "ABC") } } },
        { "lines", Valid() with { Lines = [], Total = 0m } },
        { "line_description", Valid() with { Lines = [Line("ALL", 1, 100m) with { Description = " " }], Total = 100m } },
        { "line_quantity", Valid() with { Lines = [Line("ALL", 1, 100m) with { Quantity = 0 }], Total = 100m } },
        { "line_unit_price", Valid() with { Lines = [Line("ALL", 1, 100m) with { UnitPrice = 100.5m }], Total = 100m } },
        { "line_unit_price", Valid() with { Lines = [Line("ALL", 1, 100m) with { UnitPrice = -1m, LineTotal = -1m }], Total = -1m } },
        { "line_total", Valid() with { Lines = [Line("ALL", 2, 100m) with { LineTotal = 100m }], Total = 100m } },
        { "total", Valid() with { Total = 1m } },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void AnInconsistentSnapshotIsRefusedWithAStableReasonOnly(string reason, DocumentSnapshot snapshot)
    {
        var exception = Assert.Throws<InvalidDocumentSnapshotException>(() => DocumentSnapshotRules.Validate(snapshot));
        Assert.Equal(reason, exception.Reason);
        Assert.Equal("Invalid document snapshot: " + reason, exception.Message);
    }

    [Fact]
    public void OnlyTheCurrentTemplateVersionIsSupported()
    {
        Assert.True(PdfTemplates.IsSupported(PdfTemplates.Current));
        Assert.False(PdfTemplates.IsSupported(0));
        Assert.False(PdfTemplates.IsSupported(PdfTemplates.Current + 1));
    }

    private static DocumentSnapshot Valid()
    {
        DocumentLineSnapshot[] lines = [Line("ALL", 2, 12500m), Line("ALL", 1, 3000m)];
        return new DocumentSnapshot(
            "QUO",
            "QUO-2026-00001",
            new DateOnly(2026, 12, 14),
            "ALL",
            new LaboratorySnapshot("Laboratori", "L00000000A", null, null, null, null, null, null),
            new CustomerSnapshot("Klinika", null, null, null, null),
            null,
            new DateOnly(2027, 1, 14),
            PrintPatientReferences: true,
            lines,
            Money.Total(lines.Select(line => line.LineTotal)),
            null);
    }

    private static DocumentLineSnapshot Line(string currency, int quantity, decimal price) =>
        new("P-1", "Kurorë", "ORD-2026-00001", "PAC-1", quantity, price, Money.LineTotal(currency, quantity, price));
}
