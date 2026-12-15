using System.Text;
using DentalLab.Application.Documents;
using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using DentalLab.Infrastructure.Documents;
using UglyToad.PdfPig;

namespace DentalLab.Integration.Tests.Documents;

/// <summary>
/// The quotation and non-fiscal invoice template (T19, D015, D020), checked by reading the generated
/// PDFs back: text and Albanian letters, embedded local fonts, amounts at the currency scale, the
/// patient-reference setting, optional fields, the logo, pagination with repeated headings and page
/// numbers, wrapping inside the page, and refusal of inconsistent snapshots. No database or network.
/// </summary>
public sealed class PdfRenderingTests
{
    private const double A4Width = 595.0;
    private const double A4Height = 842.0;

    private readonly MigraDocPdfRenderer _renderer = new();

    [Fact]
    public void AQuotationShowsItsSnapshotWithAlbanianLettersAndEmbeddedLocalFonts()
    {
        var snapshot = PdfTestData.QuotationInAll();

        var pdf = _renderer.Render(snapshot, PdfTemplates.Current, logo: null);

        using var document = PdfDocument.Open(pdf);
        Assert.Equal(1, document.NumberOfPages);
        var page = document.GetPage(1);
        Assert.Equal(A4Width, page.Width, 0);
        Assert.Equal(A4Height, page.Height, 0);

        var text = PdfTestData.AllText(pdf);
        Assert.Contains("PREVENTIV", text, StringComparison.Ordinal);
        Assert.Contains("Dokument jofiskal", text, StringComparison.Ordinal);
        Assert.Contains("QUO-2026-00042", text, StringComparison.Ordinal);
        Assert.Contains("14.12.2026", text, StringComparison.Ordinal);
        Assert.Contains("Vlefshëm deri më: 13.01.2027", text, StringComparison.Ordinal);
        Assert.Contains("Laboratori Dentar Çelësi i Buzëqeshjes", text, StringComparison.Ordinal);
        Assert.Contains("NIPT: L91234567A", text, StringComparison.Ordinal);
        Assert.Contains("Klinika Dentare Ëndrra & Çelësi", text, StringComparison.Ordinal);
        Assert.Contains("NIPT: K81234567B", text, StringComparison.Ordinal);
        Assert.Contains("Dentisti: Dr. Ëlira Çani", text, StringComparison.Ordinal);
        Assert.Contains("Kurorë zirkoni (monolitike)", text, StringComparison.Ordinal);
        Assert.Contains("Kodi: ZR-01 · Porosia: ORD-2026-00017", text, StringComparison.Ordinal);
        Assert.Contains("12 500 ALL 37 500 ALL", text, StringComparison.Ordinal); // unit price and line total
        Assert.Contains("0 ALL 0 ALL", text, StringComparison.Ordinal); // explicit zero, never hidden
        Assert.Contains("Totali (ALL) 64 500 ALL", text, StringComparison.Ordinal);
        Assert.Contains("Shënime", text, StringComparison.Ordinal);
        Assert.Contains("Ngjyra sipas udhëzimit të klinikës.", text, StringComparison.Ordinal);
        Assert.Contains("Faqja 1 nga 1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Të dhënat bankare", text, StringComparison.Ordinal); // no bank account in this snapshot
        foreach (var letter in new[] { "ë", "Ë", "ç", "Ç" })
        {
            Assert.Contains(letter, text, StringComparison.Ordinal);
        }

        // Every glyph comes from the embedded Noto Sans faces; nothing refers to an installed or remote font.
        Assert.All(page.Letters, letter => Assert.Matches("^[A-Z]{6}\\+Noto Sans( Regular|,Bold)$", letter.FontName)); // embedded subsets
        var raw = Encoding.Latin1.GetString(pdf);
        Assert.Contains("/FontFile2", raw, StringComparison.Ordinal);
        foreach (var external in new[] { "/URI", "/Launch", "/GoToR", "/SubmitForm", "/JavaScript", "/EmbeddedFile" })
        {
            Assert.DoesNotContain(external, raw, StringComparison.Ordinal); // no links, actions or remote content
        }
    }

    [Fact]
    public void AnInvoiceIsMarkedNonFiscalAndShowsTheBankAccountOfItsCurrency()
    {
        var laboratory = PdfTestData.Laboratory(bank: new BankAccountSnapshot("Banka Shembull sh.a.", "AL35 2021 1109 0000 0000 0123 4567", "BSHEALTR"));
        var snapshot = PdfTestData.Snapshot(
            DocumentTypes.Invoice,
            Currencies.Eur,
            [
                PdfTestData.Line(Currencies.Eur, "Kurorë e përkohshme", 2, 617.25m),
                PdfTestData.Line(Currencies.Eur, "Riparim i vogël (falas)", 1, 0m),
            ],
            laboratory: laboratory);

        var text = PdfTestData.AllText(_renderer.Render(snapshot, PdfTemplates.Current, logo: null));

        Assert.Contains("FATURË", text, StringComparison.Ordinal);
        Assert.Contains("Dokument jofiskal", text, StringComparison.Ordinal);
        Assert.Contains("Faturë INV-2026-00042 · Dokument jofiskal · Faqja 1 nga 1", text, StringComparison.Ordinal);
        Assert.Contains("617,25 EUR 1 234,50 EUR", text, StringComparison.Ordinal);
        Assert.Contains("0,00 EUR 0,00 EUR", text, StringComparison.Ordinal);
        Assert.Contains("Totali (EUR) 1 234,50 EUR", text, StringComparison.Ordinal);
        Assert.Contains("Të dhënat bankare (EUR)", text, StringComparison.Ordinal);
        Assert.Contains("IBAN: AL35 2021 1109 0000 0000 0123 4567", text, StringComparison.Ordinal);
        Assert.Contains("SWIFT: BSHEALTR", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PREVENTIV", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Vlefshëm", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ALL", text, StringComparison.Ordinal); // one currency only, never converted
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PatientReferencesArePrintedOnlyWhenTheDocumentSettingAllowsIt(bool print)
    {
        var text = PdfTestData.AllText(_renderer.Render(PdfTestData.QuotationInAll(printPatientReferences: print), PdfTemplates.Current, logo: null));

        // Compared without whitespace: a reference may wrap at its hyphens.
        Assert.Equal(print, text.Replace(" ", string.Empty, StringComparison.Ordinal).Contains(PdfTestData.PatientMarker, StringComparison.Ordinal));
        Assert.Equal(print, text.Contains("Pacienti:", StringComparison.Ordinal));
        Assert.Contains("Porosia: ORD-2026-00017", text, StringComparison.Ordinal); // order references stay
    }

    [Fact]
    public void OptionalFieldsMayBeMissing()
    {
        var laboratory = new LaboratorySnapshot("Laboratori", null, null, null, null, null, null, null);
        var snapshot = PdfTestData.Snapshot(
            DocumentTypes.Invoice,
            Currencies.All,
            [PdfTestData.Line(Currencies.All, "Punim", 1, 1_000m)],
            laboratory: laboratory,
            dentist: null) with { Customer = new CustomerSnapshot("Klient", null, null, null, null) };

        var text = PdfTestData.AllText(_renderer.Render(snapshot, PdfTemplates.Current, logo: null));

        Assert.Contains("Laboratori", text, StringComparison.Ordinal);
        Assert.Contains("Klient", text, StringComparison.Ordinal);
        Assert.Contains("Totali (ALL) 1 000 ALL", text, StringComparison.Ordinal);
        foreach (var absent in new[] { "NIPT", "Tel.", "Email", "Dentisti", "Shënime", "Të dhënat bankare", "Kodi:", "Porosia:", "Pacienti:" })
        {
            Assert.DoesNotContain(absent, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheLogoIsEmbeddedOnlyWhenTheSnapshotHasOne()
    {
        var logo = PdfTestData.Png(120, 40, 0x1F, 0x4E, 0x79);

        using (var withLogo = PdfDocument.Open(_renderer.Render(PdfTestData.QuotationInAll(), PdfTemplates.Current, logo)))
        {
            var image = Assert.Single(withLogo.GetPage(1).GetImages());
            Assert.Equal(120, image.WidthInSamples);
            Assert.Equal(40, image.HeightInSamples);
            Assert.True(image.BoundingBox.Right <= A4Width - 45 && image.BoundingBox.Top <= A4Height - 45 && image.BoundingBox.Bottom > A4Height / 2); // top right, inside the margins
        }

        using var withoutLogo = PdfDocument.Open(_renderer.Render(PdfTestData.QuotationInAll(), PdfTemplates.Current, logo: null));
        Assert.Empty(withoutLogo.GetPage(1).GetImages());
    }

    [Fact]
    public void ManyLinesFlowOverPagesWithRepeatedHeadingsPageNumbersAndTheTotalOnce()
    {
        var snapshot = PdfTestData.InvoiceInEur(140);

        var pdf = _renderer.Render(snapshot, PdfTemplates.Current, logo: null);

        var pages = PdfTestData.PageTexts(pdf);
        Assert.True(pages.Count >= 4, $"Expected several pages, got {pages.Count}.");
        for (var index = 0; index < pages.Count; index++)
        {
            Assert.Contains("Nr. Përshkrimi Sasia Çmimi për njësi Vlera", pages[index], StringComparison.Ordinal); // repeated heading
            Assert.Contains($"Faqja {index + 1} nga {pages.Count}", pages[index], StringComparison.Ordinal);
            Assert.Contains("Rresht", pages[index], StringComparison.Ordinal); // no blank or heading-only page
        }

        var all = string.Join("\n", pages);
        for (var line = 1; line <= 140; line++)
        {
            Assert.Equal(1, PdfTestData.Count(all, $"Rresht {line:D3}:")); // each line exactly once, none lost
        }

        Assert.Equal(1, PdfTestData.Count(all, "Totali (EUR)"));
        Assert.Contains("Totali (EUR) " + DocumentSnapshotRules.FormatAmount(snapshot.Total, Currencies.Eur), pages[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(PdfTestData.PatientMarker, all, StringComparison.Ordinal); // setting off
    }

    [Fact]
    public void LongTextWrapsInsideThePageAndKeepsEveryCharacter()
    {
        var longWord = "Përshkrimngjitur" + new string('Ç', 60) + "Fund";
        var longName = string.Join(" ", Enumerable.Repeat("Klinika Stomatologjike Universitare e Specializuar", 4));
        var snapshot = PdfTestData.Snapshot(
            DocumentTypes.Quotation,
            Currencies.All,
            [
                PdfTestData.Line(Currencies.All, longWord, 1, 9_999_999_999_999_999m),
                PdfTestData.Line(Currencies.All, new string('W', 70), 1, 0m), // the widest Latin glyph
                PdfTestData.Line(Currencies.All, string.Join(" ", Enumerable.Repeat("përshkrim i gjatë me shumë fjalë", 25)), 2, 0m),
            ],
            notes: string.Join("\n", Enumerable.Repeat("Shënim i gjatë për punimin, me fjali të plota dhe të përsëritura.", 12))) with
        {
            Customer = new CustomerSnapshot(longName, "K81234567B", string.Join(", ", Enumerable.Repeat("Rruga Ismail Qemali", 6)), null, "nje.adrese.shume.e.gjate.pa.hapesira@klinika-shembull.test"),
        };

        var pdf = _renderer.Render(snapshot, PdfTemplates.Current, logo: null);

        using var document = PdfDocument.Open(pdf);
        foreach (var page in document.GetPages())
        {
            Assert.All(page.Letters, letter =>
            {
                Assert.InRange(letter.BoundingBox.Left, 40, A4Width - 40); // within the 18 mm margins (51 pt) plus tolerance
                Assert.InRange(letter.BoundingBox.Right, 40, A4Width - 40);
                Assert.InRange(letter.BoundingBox.Bottom, 20, A4Height - 40);
            });
        }

        var compact = PdfTestData.AllText(pdf).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
        Assert.Contains(longWord, compact, StringComparison.Ordinal); // wrapped, not cut
        Assert.Contains("nje.adrese.shume.e.gjate.pa.hapesira@klinika-shembull.test", compact, StringComparison.Ordinal);
        Assert.Contains("9999999999999999ALL", compact, StringComparison.Ordinal); // the largest storable ALL amount
    }

    [Fact]
    public void InconsistentSnapshotsAndUnknownTemplatesAreRefusedWithoutContentInTheMessage()
    {
        var valid = PdfTestData.QuotationInAll();
        var cases = new (DocumentSnapshot Snapshot, string Reason)[]
        {
            (valid with { Total = valid.Total + 1 }, "total"),
            (valid with { Lines = [valid.Lines[0] with { LineTotal = valid.Lines[0].LineTotal - 1 }, .. valid.Lines.Skip(1)] }, "line_total"),
            (valid with { Lines = [valid.Lines[0] with { UnitPrice = 12_500.5m }, .. valid.Lines.Skip(1)] }, "line_unit_price"),
            (valid with { Lines = [] }, "lines"),
            (valid with { Currency = "USD" }, "currency"),
            (valid with { Number = "INV-2026-00042" }, "number"),
            (valid with { DocumentType = DocumentTypes.Order, Number = "ORD-2026-00001" }, "document_type"),
            (PdfTestData.InvoiceInEur(2) with { ValidUntil = new DateOnly(2027, 1, 1) }, "valid_until"),
        };

        foreach (var (snapshot, reason) in cases)
        {
            var exception = Assert.Throws<InvalidDocumentSnapshotException>(() => _renderer.Render(snapshot, PdfTemplates.Current, logo: null));
            Assert.Equal(reason, exception.Reason);
            Assert.DoesNotContain(PdfTestData.PatientMarker, exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Klinika", exception.Message, StringComparison.Ordinal);
        }

        var template = Assert.Throws<InvalidDocumentSnapshotException>(() => _renderer.Render(valid, PdfTemplates.Current + 1, logo: null));
        Assert.Equal("template_version", template.Reason);
    }

    [Fact]
    public void TheEmbeddedFontsAreTheLicensedNotoSansFaces()
    {
        foreach (var face in new[] { "NotoSans-Regular", "NotoSans-Bold" })
        {
            var font = PdfFonts.Read(face);
            Assert.NotNull(font);
            Assert.Equal(new byte[] { 0x00, 0x01, 0x00, 0x00 }, font![..4]); // TrueType outlines
            Assert.Contains("Noto Sans", Encoding.BigEndianUnicode.GetString(font), StringComparison.Ordinal); // name table
        }

        Assert.Null(PdfFonts.Read("Arial"));
    }

    /// <summary>
    /// Writes synthetic sample PDFs to the git-ignored <c>.tmp/pdf-samples</c> folder for manual review
    /// (never to a DentalLab data root), after checking each one structurally.
    /// </summary>
    [Fact]
    public void WritesSamplePdfsForManualReview()
    {
        var logo = PdfTestData.Png(300, 100, 0x1F, 0x4E, 0x79);
        var bank = new BankAccountSnapshot("Banka Shembull sh.a.", "AL35 2021 1109 0000 0000 0123 4567", "BSHEALTR");
        var longTexts = PdfTestData.Snapshot(
            DocumentTypes.Quotation,
            Currencies.All,
            [
                PdfTestData.Line(Currencies.All, "Protezë skeletike me kroshetë, përgatitje e modelit, provë e strukturës metalike, vendosje e dhëmbëve dhe përfundim në akrilik termopolimerizues, sipas udhëzimeve të hollësishme të klinikës", 1, 48_000m, "ORD-2026-00101", PdfTestData.PatientMarker, "PS-11"),
                PdfTestData.Line(Currencies.All, "Kurorë", 1, 9_000m, "ORD-2026-00102", null, "KR-01"),
            ],
            printPatientReferences: false,
            laboratory: PdfTestData.Laboratory(bank: bank),
            notes: "Ky preventiv përfshin vetëm punimet e laboratorit. Çdo ndryshim në plan sjell një preventiv të ri.",
            validUntil: new DateOnly(2027, 2, 28)) with
        {
            Customer = new CustomerSnapshot("Qendra Shëndetësore Stomatologjike \"Buzëqeshja e Çiltër\" – Dega Elbasan", "K81234567B", "Lagjja Kongresi i Elbasanit, Rruga Qemal Stafa, Pallati 14, Hyrja 3, Ap. 22, Elbasan", "+355 54 400 500", null),
        };

        var samples = new (string File, DocumentSnapshot Snapshot, byte[]? Logo, int MinPages)[]
        {
            ("1-preventiv-ALL-nje-faqe-me-logo-me-pacient.pdf", PdfTestData.QuotationInAll(), logo, 1),
            ("2-fature-EUR-shume-faqe-pa-logo-pa-pacient.pdf", PdfTestData.InvoiceInEur(60, PdfTestData.Laboratory(bank: bank with { Iban = "AL47 2121 1009 0000 0002 3569 8741" }), printPatientReferences: false), null, 2),
            ("3-preventiv-ALL-tekste-te-gjata-pa-pacient.pdf", longTexts, logo, 1),
            ("4-fature-EUR-me-logo-me-pacient.pdf", PdfTestData.InvoiceInEur(6, PdfTestData.Laboratory(bank: bank), printPatientReferences: true), logo, 1),
        };

        var folder = PdfTestData.SamplesFolder();
        foreach (var (file, snapshot, sampleLogo, minPages) in samples)
        {
            var pdf = _renderer.Render(snapshot, PdfTemplates.Current, sampleLogo);
            using (var document = PdfDocument.Open(pdf))
            {
                Assert.True(document.NumberOfPages >= minPages);
            }

            var text = PdfTestData.AllText(pdf);
            Assert.Contains(snapshot.Number, text, StringComparison.Ordinal);
            File.WriteAllBytes(Path.Combine(folder, file), pdf);
            File.WriteAllText(Path.Combine(folder, file + ".txt"), text); // the extracted text, for comparison
        }
    }

    [Fact]
    public void RenderingTheSameSnapshotAgainShowsTheSameContent()
    {
        var snapshot = PdfTestData.QuotationInAll();

        var first = PdfTestData.PageTexts(_renderer.Render(snapshot, PdfTemplates.Current, logo: null));
        var second = PdfTestData.PageTexts(_renderer.Render(snapshot, PdfTemplates.Current, logo: null));

        Assert.Equal(first, second);
    }
}
