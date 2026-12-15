using System.Globalization;
using DentalLab.Application.Documents;
using DentalLab.Domain.Documents;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

namespace DentalLab.Infrastructure.Documents;

/// <summary>
/// Template version 1 of the quotation and non-fiscal invoice PDFs (D015, D020): A4, one shared
/// minimalist layout, Albanian labels, embedded Noto Sans fonts, MigraDoc for composition and
/// pagination, PDFsharp (Core build, no GDI+/WPF) for output. Only snapshot values are printed;
/// amounts are the persisted ones, written at the currency's scale.
/// </summary>
public sealed class MigraDocPdfRenderer : IPdfRenderer
{
    private const double ContentWidthMm = 174; // A4 210 mm − 2 × 18 mm margins
    private const double LogoColumnMm = 60;
    private const double CustomerColumnMm = 104;
    private const double CellPaddingMm = 2.5; // MigraDoc's default left + right cell padding

    /// <summary>
    /// Millimetres per point of font size taken by the widest Latin glyphs (W, M: about 0.9 em); used
    /// to cap unbroken runs so even a word of wide letters wraps inside its column.
    /// </summary>
    private const double WideGlyphMmPerPoint = 0.32;

    private const double BodySize = 9;
    private const double SmallSize = 8;

    // Lines table: Nr., description, quantity, unit price, line total.
    private static readonly double[] LineColumnsMm = [9, ContentWidthMm - 9 - 16 - 32 - 32, 16, 32, 32];

    // PDFsharp keeps global font state; rendering one document at a time keeps it simple and safe.
    private static readonly Lock RenderGate = new();

    private static readonly Color RuleColor = new(0xBF, 0xBF, 0xBF);
    private static readonly Color HeaderShade = new(0xF2, 0xF2, 0xF2);
    private static readonly Color MutedText = new(0x59, 0x59, 0x59);

    public byte[] Render(DocumentSnapshot snapshot, int templateVersion, byte[]? logo)
    {
        if (!PdfTemplates.IsSupported(templateVersion))
        {
            throw new InvalidDocumentSnapshotException("template_version");
        }

        DocumentSnapshotRules.Validate(snapshot);
        PdfFonts.EnsureInstalled();

        lock (RenderGate)
        {
            var renderer = new PdfDocumentRenderer { Document = Compose(snapshot, logo) };
            renderer.RenderDocument();
            renderer.PdfDocument.Info.Title = snapshot.Number;
            renderer.PdfDocument.Info.Creator = "DentalLab";

            using var output = new MemoryStream();
            renderer.PdfDocument.Save(output, false);
            return output.ToArray();
        }
    }

    private static Document Compose(DocumentSnapshot snapshot, byte[]? logo)
    {
        var document = new Document();
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = PdfFonts.Family;
        normal.Font.Size = BodySize;

        var section = document.AddSection();
        var page = section.PageSetup;
        page.PageFormat = PageFormat.A4;
        page.Orientation = Orientation.Portrait;
        page.TopMargin = Unit.FromMillimeter(18);
        page.BottomMargin = Unit.FromMillimeter(22);
        page.LeftMargin = Unit.FromMillimeter(18);
        page.RightMargin = Unit.FromMillimeter(18);
        page.FooterDistance = Unit.FromMillimeter(10);

        AddFooter(section, snapshot);
        AddLaboratory(section, snapshot.Laboratory, logo);
        AddTitle(section, snapshot);
        AddParties(section, snapshot);
        AddLines(section, snapshot);
        AddNotes(section, snapshot.Notes);
        AddBankAccount(section, snapshot);
        return document;
    }

    private static string Title(string documentType) => documentType == DocumentTypes.Quotation ? "Preventiv" : "Faturë";

    /// <summary>How many characters of one word fit on a line of the given width and font size.</summary>
    private static int MaxRun(double widthMm, double fontSize) => Math.Max(8, (int)((widthMm - CellPaddingMm) / (WideGlyphMmPerPoint * fontSize)));

    private static void AddFooter(Section section, DocumentSnapshot snapshot)
    {
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.Font.Size = SmallSize;
        footer.Format.Font.Color = MutedText;
        footer.AddText($"{Title(snapshot.DocumentType)} {snapshot.Number} · Dokument jofiskal · Faqja ");
        footer.AddPageField();
        footer.AddText(" nga ");
        footer.AddNumPagesField();
    }

    private static void AddLaboratory(Section section, LaboratorySnapshot laboratory, byte[]? logo)
    {
        var identityWidth = logo is null ? ContentWidthMm : ContentWidthMm - LogoColumnMm;
        var table = section.AddTable();
        table.Borders.Width = 0;
        table.AddColumn(Unit.FromMillimeter(identityWidth));
        if (logo is not null)
        {
            table.AddColumn(Unit.FromMillimeter(LogoColumnMm));
        }

        var row = table.AddRow();
        var identity = row.Cells[0];
        var name = identity.AddParagraph();
        name.Format.Font.Size = 12;
        name.Format.Font.Bold = true;
        AddWrapped(name, laboratory.Name, MaxRun(identityWidth, 12));

        var run = MaxRun(identityWidth, BodySize);
        AddDetail(identity, "NIPT", laboratory.BusinessIdentifier, run);
        AddDetail(identity, null, laboratory.Address, run);
        AddDetail(identity, "Tel.", laboratory.Phone, run);
        AddDetail(identity, "Email", laboratory.Email, run);
        AddDetail(identity, null, laboratory.Website, run);

        if (logo is not null)
        {
            var cell = row.Cells[1];
            cell.Format.Alignment = ParagraphAlignment.Right;
            var image = cell.AddParagraph().AddImage("base64:" + Convert.ToBase64String(logo));
            image.LockAspectRatio = true;
            image.Height = Unit.FromMillimeter(20);
            image.Width = Unit.FromMillimeter(LogoColumnMm - 4);
        }
    }

    private static void AddTitle(Section section, DocumentSnapshot snapshot)
    {
        var title = section.AddParagraph(Title(snapshot.DocumentType).ToUpperInvariant());
        title.Format.SpaceBefore = Unit.FromMillimeter(8);
        title.Format.Font.Size = 16;
        title.Format.Font.Bold = true;

        var fiscal = section.AddParagraph("Dokument jofiskal");
        fiscal.Format.Font.Size = 10;
        fiscal.Format.Font.Bold = true;
        fiscal.Format.SpaceAfter = Unit.FromMillimeter(5);
    }

    private static void AddParties(Section section, DocumentSnapshot snapshot)
    {
        var detailsWidth = ContentWidthMm - CustomerColumnMm;
        var table = section.AddTable();
        table.Borders.Width = 0;
        table.AddColumn(Unit.FromMillimeter(CustomerColumnMm));
        table.AddColumn(Unit.FromMillimeter(detailsWidth));

        var row = table.AddRow();
        var customerCell = row.Cells[0];
        var run = MaxRun(CustomerColumnMm, BodySize);
        var heading = customerCell.AddParagraph("Klienti");
        heading.Format.Font.Color = MutedText;
        var customerName = customerCell.AddParagraph();
        customerName.Format.Font.Bold = true;
        AddWrapped(customerName, snapshot.Customer.Name, run);
        AddDetail(customerCell, "NIPT", snapshot.Customer.BusinessIdentifier, run);
        AddDetail(customerCell, null, snapshot.Customer.Address, run);
        AddDetail(customerCell, "Tel.", snapshot.Customer.Phone, run);
        AddDetail(customerCell, "Email", snapshot.Customer.Email, run);
        AddDetail(customerCell, "Dentisti", snapshot.DentistName, run);

        var details = row.Cells[1];
        var detailsRun = MaxRun(detailsWidth, BodySize);
        AddDetail(details, "Numri", snapshot.Number, detailsRun);
        AddDetail(details, "Data", DocumentSnapshotRules.FormatDate(snapshot.IssueDate), detailsRun);
        AddDetail(details, "Monedha", snapshot.Currency, detailsRun);
        if (snapshot.ValidUntil is { } validUntil)
        {
            AddDetail(details, "Vlefshëm deri më", DocumentSnapshotRules.FormatDate(validUntil), detailsRun);
        }

        section.AddParagraph().Format.SpaceAfter = Unit.FromMillimeter(4);
    }

    private static void AddLines(Section section, DocumentSnapshot snapshot)
    {
        var table = section.AddTable();
        table.Borders.Width = 0;
        table.TopPadding = Unit.FromMillimeter(1.2);
        table.BottomPadding = Unit.FromMillimeter(1.2);
        foreach (var width in LineColumnsMm)
        {
            table.AddColumn(Unit.FromMillimeter(width));
        }

        // The heading row repeats on every page.
        var heading = table.AddRow();
        heading.HeadingFormat = true;
        heading.Shading.Color = HeaderShade;
        heading.Format.Font.Bold = true;
        heading.Borders.Bottom.Width = 0.75;
        heading.Borders.Bottom.Color = RuleColor;
        string[] titles = ["Nr.", "Përshkrimi", "Sasia", "Çmimi për njësi", "Vlera"];
        for (var column = 0; column < titles.Length; column++)
        {
            var paragraph = heading.Cells[column].AddParagraph(titles[column]);
            paragraph.Format.Alignment = column >= 2 ? ParagraphAlignment.Right : ParagraphAlignment.Left;
        }

        var descriptionRun = MaxRun(LineColumnsMm[1], BodySize);
        var referenceRun = MaxRun(LineColumnsMm[1], SmallSize);
        Row? last = null;
        for (var index = 0; index < snapshot.Lines.Count; index++)
        {
            var line = snapshot.Lines[index];
            var row = table.AddRow();
            row.Borders.Bottom.Width = 0.5;
            row.Borders.Bottom.Color = RuleColor;
            row.Cells[0].AddParagraph((index + 1).ToString(CultureInfo.InvariantCulture));

            AddWrapped(row.Cells[1].AddParagraph(), line.Description, descriptionRun);
            var references = References(line, snapshot.PrintPatientReferences);
            if (references.Length > 0)
            {
                var reference = row.Cells[1].AddParagraph();
                reference.Format.Font.Size = SmallSize;
                reference.Format.Font.Color = MutedText;
                AddWrapped(reference, references, referenceRun);
            }

            AddAmountCell(row.Cells[2], line.Quantity.ToString(CultureInfo.InvariantCulture));
            AddAmountCell(row.Cells[3], DocumentSnapshotRules.FormatAmount(line.UnitPrice, snapshot.Currency));
            AddAmountCell(row.Cells[4], DocumentSnapshotRules.FormatAmount(line.LineTotal, snapshot.Currency));
            last = row;
        }

        // The total is the table's last row and never starts a page on its own.
        last!.KeepWith = 1;
        var total = table.AddRow();
        total.Format.Font.Bold = true;
        total.Format.Font.Size = 10;
        total.TopPadding = Unit.FromMillimeter(2);
        total.Cells[0].MergeRight = 3;
        var label = total.Cells[0].AddParagraph($"Totali ({snapshot.Currency})");
        label.Format.Alignment = ParagraphAlignment.Right;
        AddAmountCell(total.Cells[4], DocumentSnapshotRules.FormatAmount(snapshot.Total, snapshot.Currency));
    }

    private static string References(DocumentLineSnapshot line, bool printPatientReferences)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(line.ProductCode))
        {
            parts.Add("Kodi: " + line.ProductCode);
        }

        if (!string.IsNullOrWhiteSpace(line.OrderNumber))
        {
            parts.Add("Porosia: " + line.OrderNumber);
        }

        if (printPatientReferences && !string.IsNullOrWhiteSpace(line.PatientReference))
        {
            parts.Add("Pacienti: " + line.PatientReference);
        }

        return string.Join(" · ", parts);
    }

    private static void AddNotes(Section section, string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return;
        }

        var heading = section.AddParagraph("Shënime");
        heading.Format.SpaceBefore = Unit.FromMillimeter(6);
        heading.Format.Font.Bold = true;
        heading.Format.KeepWithNext = true;
        var paragraph = section.AddParagraph();
        var run = MaxRun(ContentWidthMm, BodySize);
        var lines = notes.Trim().Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0)
            {
                paragraph.AddLineBreak();
            }

            AddWrapped(paragraph, lines[index].TrimEnd('\r'), run);
        }
    }

    private static void AddBankAccount(Section section, DocumentSnapshot snapshot)
    {
        if (snapshot.Laboratory.BankAccount is not { } account)
        {
            return;
        }

        var heading = section.AddParagraph($"Të dhënat bankare ({snapshot.Currency})");
        heading.Format.SpaceBefore = Unit.FromMillimeter(6);
        heading.Format.Font.Bold = true;
        heading.Format.KeepWithNext = true;
        var paragraph = section.AddParagraph();
        paragraph.Format.KeepTogether = true;
        var run = MaxRun(ContentWidthMm, BodySize);
        var first = true;
        foreach (var (label, value) in new[] { ("Banka", account.BankName), ("IBAN", account.Iban), ("SWIFT", account.Swift) })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (!first)
            {
                paragraph.AddLineBreak();
            }

            paragraph.AddFormattedText(label + ": ").Color = MutedText;
            AddWrapped(paragraph, value, run);
            first = false;
        }
    }

    private static void AddDetail(Cell cell, string? label, string? value, int maxRun)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var paragraph = cell.AddParagraph();
        if (label is not null)
        {
            paragraph.AddFormattedText(label + ": ").Color = MutedText;
        }

        AddWrapped(paragraph, value, maxRun);
    }

    private static void AddAmountCell(Cell cell, string text)
    {
        var paragraph = cell.AddParagraph(text);
        paragraph.Format.Alignment = ParagraphAlignment.Right;
    }

    /// <summary>
    /// Adds text that wraps at spaces; a word longer than <paramref name="maxRun"/> characters (a long
    /// code, e-mail or IBAN without spaces) continues on the next line instead of running past its
    /// column. The characters themselves are never changed.
    /// </summary>
    private static void AddWrapped(Paragraph paragraph, string text, int maxRun)
    {
        var words = text.Trim().Split(' ');
        for (var index = 0; index < words.Length; index++)
        {
            if (index > 0)
            {
                paragraph.AddText(" ");
            }

            var word = words[index];
            for (var start = 0; start < word.Length; start += maxRun)
            {
                if (start > 0)
                {
                    paragraph.AddLineBreak();
                }

                paragraph.AddText(word.Substring(start, Math.Min(maxRun, word.Length - start)));
            }
        }
    }
}
