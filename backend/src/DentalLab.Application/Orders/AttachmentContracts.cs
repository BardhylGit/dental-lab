using System.Text;
using DentalLab.Application.Identity;

namespace DentalLab.Application.Orders;

/// <summary>Stable error codes of order attachments (T18), returned as ProblemDetails <c>code</c>.</summary>
public static class AttachmentErrorCodes
{
    /// <summary>415: the file extension is not on the allowlist (JPG/JPEG, PNG, PDF, STL, PLY, OBJ).</summary>
    public const string TypeNotAllowed = "attachment_type_not_allowed";

    /// <summary>400: the content doesn't match the format its extension declares (or the file is empty).</summary>
    public const string ContentInvalid = "attachment_content_invalid";

    /// <summary>404: the attachment's record exists but its stored file can't be found (an integrity problem, logged).</summary>
    public const string FileMissing = "attachment_file_missing";
}

/// <summary>
/// The attachment formats of D018 and their content checks (T18). The extension decides the format it
/// claims; the content must match that format. The declared Content-Type is never trusted. These are
/// format checks only: they do not prove that a file is harmless or free of malware.
/// </summary>
public static class AttachmentFormats
{
    public const string Jpeg = "Jpeg";
    public const string Png = "Png";
    public const string Pdf = "Pdf";
    public const string Stl = "Stl";
    public const string Ply = "Ply";
    public const string Obj = "Obj";

    public static IReadOnlyList<string> All { get; } = [Jpeg, Png, Pdf, Stl, Ply, Obj];

    /// <summary>How much of the start of a file the content checks look at.</summary>
    public const int SniffLength = 64 * 1024;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static readonly HashSet<string> ObjKeywords = new(StringComparer.Ordinal)
    {
        "v", "vt", "vn", "vp", "f", "l", "p", "o", "g", "s", "mtllib", "usemtl",
    };

    private static readonly string[] PlyFormats = ["format ascii 1.0", "format binary_little_endian 1.0", "format binary_big_endian 1.0"];

    /// <summary>The format an (already cleaned) file name claims by its extension, or null when it isn't allowed.</summary>
    public static string? FromFileName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return Path.GetExtension(fileName).ToUpperInvariant() switch
        {
            ".JPG" or ".JPEG" => Jpeg,
            ".PNG" => Png,
            ".PDF" => Pdf,
            ".STL" => Stl,
            ".PLY" => Ply,
            ".OBJ" => Obj,
            _ => null,
        };
    }

    /// <summary>The extension of stored files of the format.</summary>
    public static string StoredExtension(string format) => format switch
    {
        Jpeg => ".jpg",
        Png => ".png",
        Pdf => ".pdf",
        Stl => ".stl",
        Ply => ".ply",
        Obj => ".obj",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown attachment format."),
    };

    /// <summary>The Content-Type of downloads; the 3D formats are plain binary downloads.</summary>
    public static string ContentType(string format) => format switch
    {
        Jpeg => "image/jpeg",
        Png => "image/png",
        Pdf => "application/pdf",
        Stl or Ply or Obj => "application/octet-stream",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown attachment format."),
    };

    /// <summary>
    /// Whether the content matches <paramref name="format"/>, from the first bytes of the file
    /// (<paramref name="prefix"/>, at most <see cref="SniffLength"/>) and its total length:
    /// <list type="bullet">
    /// <item>JPEG and PNG by their signatures; PDF by its <c>%PDF-</c> header;</item>
    /// <item>binary STL when the length is exactly 84 + 50 × the triangle count in its header; otherwise ASCII
    /// STL (<c>solid</c> … <c>facet</c>/<c>endsolid</c>, text only);</item>
    /// <item>PLY by its <c>ply</c> magic line, a known <c>format</c> line and a text header ending in <c>end_header</c>;</item>
    /// <item>OBJ as text whose lines are comments or known geometry statements, with at least one vertex.</item>
    /// </list>
    /// Text checks reject control characters and <c>&lt;</c>, so HTML, SVG and XML never pass as 3D text.
    /// </summary>
    public static bool Matches(string format, ReadOnlySpan<byte> prefix, long totalLength)
    {
        if (totalLength <= 0 || prefix.IsEmpty)
        {
            return false;
        }

        return format switch
        {
            Jpeg => prefix.StartsWith(JpegSignature) && totalLength > JpegSignature.Length,
            Png => prefix.StartsWith(PngSignature) && totalLength > PngSignature.Length,
            Pdf => IsPdf(prefix),
            Stl => IsBinaryStl(prefix, totalLength) || IsAsciiStl(prefix),
            Ply => IsPly(prefix),
            Obj => IsObj(prefix, complete: totalLength <= prefix.Length),
            _ => false,
        };
    }

    private static bool IsPdf(ReadOnlySpan<byte> prefix) =>
        prefix.Length > 6 && prefix.StartsWith("%PDF-"u8) && prefix[5] is >= (byte)'1' and <= (byte)'9';

    private static bool IsBinaryStl(ReadOnlySpan<byte> prefix, long totalLength)
    {
        if (prefix.Length < 84 || totalLength < 84 + 50)
        {
            return false;
        }

        long triangles = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(prefix.Slice(80, 4));
        return triangles > 0 && totalLength == 84 + (triangles * 50);
    }

    private static bool IsAsciiStl(ReadOnlySpan<byte> prefix)
    {
        var text = WithoutBom(prefix);
        if (!IsText(text))
        {
            return false;
        }

        var content = Encoding.ASCII.GetString(text).TrimStart();
        return content.StartsWith("solid", StringComparison.OrdinalIgnoreCase)
            && (content.Contains("facet", StringComparison.OrdinalIgnoreCase) || content.Contains("endsolid", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPly(ReadOnlySpan<byte> prefix)
    {
        if (!prefix.StartsWith("ply\n"u8) && !prefix.StartsWith("ply\r\n"u8))
        {
            return false;
        }

        var end = prefix.IndexOf("end_header"u8);
        if (end < 0 || !IsText(prefix[..end]))
        {
            return false;
        }

        var lines = Encoding.ASCII.GetString(prefix[..end]).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines.Length >= 2 && PlyFormats.Contains(lines[1], StringComparer.Ordinal);
    }

    private static bool IsObj(ReadOnlySpan<byte> prefix, bool complete)
    {
        var text = WithoutBom(prefix);
        if (!IsText(text))
        {
            return false;
        }

        var lines = Encoding.UTF8.GetString(text).Split('\n');

        // A prefix of a longer file may end inside a line: that last piece isn't checked.
        var checkedLines = complete ? lines : lines[..^1];
        var vertices = 0;
        foreach (var raw in checkedLines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var keyword = line.Split([' ', '\t'], 2)[0];
            if (!ObjKeywords.Contains(keyword))
            {
                return false;
            }

            if (keyword == "v")
            {
                vertices++;
            }
        }

        return vertices > 0;
    }

    private static ReadOnlySpan<byte> WithoutBom(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Utf8Bom) ? bytes[Utf8Bom.Length..] : bytes;

    /// <summary>Text without control characters (other than tab, CR, LF) and without <c>&lt;</c>; UTF-8 bytes above 0x7F are allowed.</summary>
    private static bool IsText(ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            if ((value < 0x20 && value is not (0x09 or 0x0A or 0x0D)) || value is 0x7F or (byte)'<')
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Display file names of attachments (T18): kept only as metadata, never used as a path.</summary>
public static class AttachmentFileNames
{
    public const int MaxLength = 255;

    /// <summary>
    /// The client's file name reduced to a safe display name: the last path segment (either separator),
    /// without control characters and quotes, trimmed and at most <see cref="MaxLength"/> characters
    /// (the extension is kept). Null when nothing usable is left.
    /// </summary>
    public static string? Clean(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var segment = fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..];
        var builder = new StringBuilder(segment.Length);
        foreach (var character in segment)
        {
            if (!char.IsControl(character) && character is not ('"' or ':' or '*' or '?' or '<' or '>' or '|'))
            {
                builder.Append(character);
            }
        }

        var cleaned = builder.ToString().Trim().TrimEnd('.');
        if (cleaned.Length == 0 || cleaned.Trim('.').Length == 0)
        {
            return null;
        }

        if (cleaned.Length <= MaxLength)
        {
            return cleaned;
        }

        var extension = Path.GetExtension(cleaned);
        return extension.Length >= MaxLength ? null : cleaned[..(MaxLength - extension.Length)] + extension;
    }
}

/// <summary>
/// An order attachment's metadata (<c>GET /api/orders/{orderId}/attachments</c>). Physical paths and
/// stored names are never exposed. <see cref="UploadedBy"/> is null when the user is unknown.
/// </summary>
public sealed record AttachmentResponse(
    Guid Id,
    Guid OrderId,
    string FileName,
    string Format,
    string ContentType,
    long SizeBytes,
    string Sha256,
    DateTime UploadedAt,
    EmployeeReference? UploadedBy);
