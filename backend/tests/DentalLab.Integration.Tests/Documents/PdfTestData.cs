using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DentalLab.Application.Documents;
using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace DentalLab.Integration.Tests.Documents;

/// <summary>
/// Deterministic, synthetic document snapshots (no real customers or patients) and helpers that read
/// generated PDFs back with PdfPig (test-only, Apache-2.0): page count, page text, fonts, images and
/// letter positions.
/// </summary>
internal static class PdfTestData
{
    public const string PatientMarker = "PAC-ARBËR-0417";

    public static readonly DateOnly IssueDate = new(2026, 12, 14);

    public static LaboratorySnapshot Laboratory(LogoReference? logo = null, BankAccountSnapshot? bank = null) => new(
        "Laboratori Dentar Çelësi i Buzëqeshjes",
        "L91234567A",
        "Rruga e Durrësit, Nr. 12, Tiranë",
        "+355 4 222 3344",
        "info@laboratori-shembull.test",
        "www.laboratori-shembull.test",
        bank,
        logo);

    public static CustomerSnapshot Customer() => new(
        "Klinika Dentare Ëndrra & Çelësi",
        "K81234567B",
        "Bulevardi Zhan d'Ark, Pallati 5, Shkallë 2, Tiranë",
        "+355 69 111 2222",
        "klinika@shembull.test");

    public static DocumentLineSnapshot Line(string currency, string description, int quantity, decimal unitPrice, string? order = null, string? patient = null, string? code = null) =>
        new(code, description, order, patient, quantity, unitPrice, Money.LineTotal(currency, quantity, unitPrice));

    public static DocumentSnapshot Snapshot(
        string documentType,
        string currency,
        IReadOnlyList<DocumentLineSnapshot> lines,
        bool printPatientReferences = true,
        LaboratorySnapshot? laboratory = null,
        string? notes = null,
        DateOnly? validUntil = null,
        string? number = null,
        string? dentist = "Dr. Ëlira Çani") => new(
        documentType,
        number ?? documentType + "-2026-00042",
        IssueDate,
        currency,
        laboratory ?? Laboratory(),
        Customer(),
        dentist,
        documentType == DocumentTypes.Quotation ? validUntil : null,
        printPatientReferences,
        lines,
        Money.Total(lines.Select(line => line.LineTotal)),
        notes);

    /// <summary>A one-page quotation in ALL with Albanian letters, a dentist, validity and notes.</summary>
    public static DocumentSnapshot QuotationInAll(LaboratorySnapshot? laboratory = null, bool printPatientReferences = true) => Snapshot(
        DocumentTypes.Quotation,
        Currencies.All,
        [
            Line(Currencies.All, "Kurorë zirkoni (monolitike)", 3, 12_500m, "ORD-2026-00017", PatientMarker, "ZR-01"),
            Line(Currencies.All, "Urë metal-qeramikë, tre elementë", 1, 27_000m, "ORD-2026-00018", "Ç.D.", "MQ-03"),
            Line(Currencies.All, "Modeli studimor (pa pagesë)", 2, 0m, null, null, "MS-00"),
        ],
        printPatientReferences,
        laboratory,
        notes: "Çmimet janë të vlefshme për çdo punim të përshkruar më sipër.\nNgjyra sipas udhëzimit të klinikës.",
        validUntil: new DateOnly(2027, 1, 13));

    /// <summary>A non-fiscal invoice in EUR with many lines (several pages).</summary>
    public static DocumentSnapshot InvoiceInEur(int lineCount, LaboratorySnapshot? laboratory = null, bool printPatientReferences = false)
    {
        var lines = Enumerable.Range(1, lineCount)
            .Select(index => Line(
                Currencies.Eur,
                index % 7 == 0
                    ? $"Rresht {index:D3}: protezë e plotë akrilike me dhëmbë të importuar, përshtatje e dyfishtë dhe kontroll i okluzionit në artikulator gjysmë të rregullueshëm"
                    : $"Rresht {index:D3}: kurorë qeramike e shtresuar",
                index % 4 + 1,
                index % 10 == 0 ? 0m : 45.5m + index,
                $"ORD-2026-{index:D5}",
                $"{PatientMarker}-{index}",
                $"KQ-{index:D3}"))
            .ToList();
        return Snapshot(DocumentTypes.Invoice, Currencies.Eur, lines, printPatientReferences, laboratory, dentist: null);
    }

    /// <summary>
    /// Text of every page in content order (the order the PDF draws it, cell by cell), with all
    /// whitespace collapsed to single spaces.
    /// </summary>
    public static IReadOnlyList<string> PageTexts(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return document.GetPages()
            .Select(page => string.Join(" ", ContentOrderTextExtractor.GetText(page).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .ToList();
    }

    public static string AllText(byte[] pdf) => string.Join("\n", PageTexts(pdf));

    /// <summary>Number of occurrences of <paramref name="value"/> in <paramref name="text"/>.</summary>
    public static int Count(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>A valid RGB PNG of one colour (for logos), built without any imaging library.</summary>
    public static byte[] Png(int width, int height, byte red, byte green, byte blue)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bit depth
        header[9] = 2; // truecolour
        WriteChunk(output, "IHDR", header);

        var raw = new byte[height * (1 + (width * 3))];
        for (var row = 0; row < height; row++)
        {
            var offset = row * (1 + (width * 3));
            for (var column = 0; column < width; column++)
            {
                raw[offset + 1 + (column * 3)] = red;
                raw[offset + 2 + (column * 3)] = green;
                raw[offset + 3 + (column * 3)] = blue;
            }
        }

        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw);
            }

            WriteChunk(output, "IDAT", compressed.ToArray());
        }

        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    /// <summary>The repository's git-ignored <c>.tmp/pdf-samples</c> folder for manual review.</summary>
    public static string SamplesFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "backend", "DentalLab.sln")))
            {
                return Directory.CreateDirectory(Path.Combine(directory.FullName, ".tmp", "pdf-samples")).FullName;
            }
        }

        return Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "dentallab-pdf-samples")).FullName;
    }

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        var crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32([.. typeBytes, .. data]));
        output.Write(crc);
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
