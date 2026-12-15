using PdfSharp.Fonts;

namespace DentalLab.Infrastructure.Documents;

/// <summary>
/// The only fonts PDFs use: Noto Sans Regular and Bold (SIL Open Font License 1.1, see
/// <c>Documents/Fonts/OFL.txt</c>), embedded in this assembly. Every requested family resolves to them,
/// so rendering never depends on fonts installed on the server or in a user profile (the IIS
/// application pool identity has none), never downloads anything, and prints Albanian letters
/// (ë, Ë, ç, Ç) identically in development and production.
/// </summary>
public sealed class PdfFonts : IFontResolver
{
    /// <summary>The family name documents use.</summary>
    public const string Family = "Noto Sans";

    private const string RegularFace = "NotoSans-Regular";
    private const string BoldFace = "NotoSans-Bold";

    private static readonly Lock Gate = new();
    private static bool _installed;

    private PdfFonts()
    {
    }

    /// <summary>
    /// Registers the resolver with PDFsharp once per process (PDFsharp's font settings are global and
    /// may be set only before the first font is used).
    /// </summary>
    public static void EnsureInstalled()
    {
        lock (Gate)
        {
            if (_installed)
            {
                return;
            }

            GlobalFontSettings.FontResolver = new PdfFonts();
            _installed = true;
        }
    }

    /// <summary>The bytes of an embedded face (for tests and the font check); null for an unknown face.</summary>
    public static byte[]? Read(string faceName)
    {
        if (faceName is not (RegularFace or BoldFace))
        {
            return null;
        }

        using var stream = typeof(PdfFonts).Assembly.GetManifestResourceStream($"DentalLab.Documents.Fonts.{faceName}.ttf")
            ?? throw new InvalidOperationException("An embedded PDF font is missing from the assembly.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Any family maps to Noto Sans; bold uses the bold face, italic is simulated.</summary>
    public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) =>
        new(bold ? BoldFace : RegularFace, mustSimulateBold: false, mustSimulateItalic: italic);

    public byte[]? GetFont(string faceName) => Read(faceName);
}
