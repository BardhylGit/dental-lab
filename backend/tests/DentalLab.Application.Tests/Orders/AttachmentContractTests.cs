using System.Buffers.Binary;
using System.Text;
using DentalLab.Application.Orders;

namespace DentalLab.Application.Tests.Orders;

/// <summary>The attachment allowlist, content checks and display names (T18, D018).</summary>
public sealed class AttachmentContractTests
{
    [Theory]
    [InlineData("scan.jpg", AttachmentFormats.Jpeg)]
    [InlineData("SCAN.JPEG", AttachmentFormats.Jpeg)]
    [InlineData("foto.png", AttachmentFormats.Png)]
    [InlineData("udhezim.pdf", AttachmentFormats.Pdf)]
    [InlineData("nofulla.STL", AttachmentFormats.Stl)]
    [InlineData("nofulla.ply", AttachmentFormats.Ply)]
    [InlineData("nofulla.obj", AttachmentFormats.Obj)]
    public void AllowedExtensionsClaimTheirFormat(string fileName, string format) =>
        Assert.Equal(format, AttachmentFormats.FromFileName(fileName));

    [Theory]
    [InlineData("arkiv.zip")]
    [InlineData("program.exe")]
    [InlineData("script.js")]
    [InlineData("faqe.html")]
    [InlineData("vizatim.svg")]
    [InlineData("foto.jpg.exe")]
    [InlineData("dokument.docx")]
    [InlineData("pa-prapashtese")]
    [InlineData("scan.stl.")]
    public void EverythingElseIsRefused(string fileName) => Assert.Null(AttachmentFormats.FromFileName(fileName));

    [Fact]
    public void ImagesAndPdfNeedTheirSignatures()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
        var pdf = "%PDF-1.7\n%âãÏÓ\n"u8.ToArray();

        Assert.True(Matches(AttachmentFormats.Png, png));
        Assert.True(Matches(AttachmentFormats.Jpeg, jpeg));
        Assert.True(Matches(AttachmentFormats.Pdf, pdf));

        // A declared type never decides: the content must match the extension's format.
        Assert.False(Matches(AttachmentFormats.Png, jpeg));
        Assert.False(Matches(AttachmentFormats.Jpeg, png));
        Assert.False(Matches(AttachmentFormats.Pdf, "<html><body>%PDF-1.7</body></html>"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Png, "MZ\x90\0\x03\0\0\0"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Jpeg, "PK\x03\x04 zip"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Pdf, "%PDF-x"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Png, []));
    }

    [Fact]
    public void BinaryStlNeedsTheExactLengthOfItsTriangles()
    {
        var stl = BinaryStl(triangles: 3);
        Assert.True(Matches(AttachmentFormats.Stl, stl));

        // A binary header that starts with "solid" (common) is still binary when the length matches.
        var solidHeader = BinaryStl(triangles: 2);
        "solid exported"u8.CopyTo(solidHeader);
        Assert.True(Matches(AttachmentFormats.Stl, solidHeader));

        Assert.False(Matches(AttachmentFormats.Stl, stl[..^1]));
        Assert.False(Matches(AttachmentFormats.Stl, [.. stl, 0]));
        Assert.False(Matches(AttachmentFormats.Stl, BinaryStl(triangles: 0)));
        Assert.False(Matches(AttachmentFormats.Stl, new byte[84 + 50]));
    }

    [Fact]
    public void AsciiStlIsTextWithFacets()
    {
        const string Stl = "solid kurore\n facet normal 0 0 1\n  outer loop\n   vertex 0 0 0\n   vertex 1 0 0\n   vertex 0 1 0\n  endloop\n endfacet\nendsolid kurore\n";
        Assert.True(Matches(AttachmentFormats.Stl, Encoding.ASCII.GetBytes(Stl)));
        Assert.True(Matches(AttachmentFormats.Stl, [0xEF, 0xBB, 0xBF, .. Encoding.ASCII.GetBytes("  " + Stl)]));

        Assert.False(Matches(AttachmentFormats.Stl, "solid only a name"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Stl, "solid x\n<script>alert(1)</script>\nfacet endsolid"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Stl, "solid x\0\0 facet"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Stl, "hello facet endsolid"u8.ToArray()));
    }

    [Theory]
    [InlineData("ply\nformat ascii 1.0\nelement vertex 1\nproperty float x\nend_header\n0.5\n")]
    [InlineData("ply\r\nformat binary_little_endian 1.0\r\ncomment skanim\r\nelement vertex 1\r\nend_header\r\n")]
    [InlineData("ply\nformat binary_big_endian 1.0\nend_header\n")]
    public void PlyNeedsItsMagicFormatAndHeaderEnd(string header) =>
        Assert.True(Matches(AttachmentFormats.Ply, [.. Encoding.ASCII.GetBytes(header), 0x00, 0xFF, 0x10]));

    [Theory]
    [InlineData("ply\nformat ascii 2.0\nend_header\n")]
    [InlineData("ply\nformat ascii 1.0\nelement vertex 1\n")]
    [InlineData("PLY\nformat ascii 1.0\nend_header\n")]
    [InlineData("ply\nformat ascii 1.0\n<svg/>\nend_header\n")]
    [InlineData("<html>ply\nformat ascii 1.0\nend_header\n")]
    public void OtherPlyHeadersAreRefused(string header) =>
        Assert.False(Matches(AttachmentFormats.Ply, Encoding.ASCII.GetBytes(header)));

    [Fact]
    public void ObjIsTextWithKnownStatementsAndAVertex()
    {
        const string Obj = "# skanim\nmtllib a.mtl\no kurore\nv 0 0 0\nv 1 0 0\r\nv 0 1 0\nvn 0 0 1\nvt 0 0\ns off\ng grup\nusemtl m\nf 1 2 3\n\n";
        Assert.True(Matches(AttachmentFormats.Obj, Encoding.UTF8.GetBytes(Obj)));

        Assert.False(Matches(AttachmentFormats.Obj, "# vetëm koment\n"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Obj, "v 0 0 0\n<script>x</script>\n"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Obj, "v 0 0 0\nrm -rf /\n"u8.ToArray()));
        Assert.False(Matches(AttachmentFormats.Obj, "MZ\x90\0v 0 0 0\n"u8.ToArray()));
    }

    [Fact]
    public void AnObjPrefixMayEndInsideALine()
    {
        var line = "v 0.123456 0.123456 0.123456\n";
        var text = string.Concat(Enumerable.Repeat(line, (AttachmentFormats.SniffLength / line.Length) + 10));
        var bytes = Encoding.ASCII.GetBytes(text);

        // Only the prefix is checked; its last, cut line is ignored.
        Assert.True(AttachmentFormats.Matches(AttachmentFormats.Obj, bytes.AsSpan(0, AttachmentFormats.SniffLength), bytes.Length));
    }

    [Theory]
    [InlineData("foto.jpg", "foto.jpg")]
    [InlineData("C:\\Users\\teknik\\Desktop\\skanim.stl", "skanim.stl")]
    [InlineData("../../etc/passwd.png", "passwd.png")]
    [InlineData("..\\..\\windows\\win.ini.pdf", "win.ini.pdf")]
    [InlineData("  emër me hapësira.obj  ", "emër me hapësira.obj")]
    [InlineData("a\u0000b\r\nc\".png", "abc.png")]
    [InlineData("x:y*z?<>|.pdf", "xyz.pdf")]
    public void DisplayNamesAreTheLastSegmentWithoutControlCharacters(string raw, string expected) =>
        Assert.Equal(expected, AttachmentFileNames.Clean(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("dir/")]
    [InlineData("..")]
    [InlineData("...")]
    public void UnusableNamesAreRefused(string? raw) => Assert.Null(AttachmentFileNames.Clean(raw));

    [Fact]
    public void LongNamesKeepTheirExtension()
    {
        var cleaned = AttachmentFileNames.Clean(new string('a', 400) + ".stl");
        Assert.NotNull(cleaned);
        Assert.Equal(AttachmentFileNames.MaxLength, cleaned.Length);
        Assert.EndsWith(".stl", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void ThreeDFormatsDownloadAsBinaryAndEveryFormatHasAStoredExtension()
    {
        Assert.Equal("application/octet-stream", AttachmentFormats.ContentType(AttachmentFormats.Stl));
        Assert.Equal("application/octet-stream", AttachmentFormats.ContentType(AttachmentFormats.Ply));
        Assert.Equal("application/octet-stream", AttachmentFormats.ContentType(AttachmentFormats.Obj));
        Assert.Equal("image/png", AttachmentFormats.ContentType(AttachmentFormats.Png));
        Assert.All(AttachmentFormats.All, format => Assert.StartsWith(".", AttachmentFormats.StoredExtension(format), StringComparison.Ordinal));
    }

    private static bool Matches(string format, byte[] content) =>
        AttachmentFormats.Matches(format, content.AsSpan(0, Math.Min(content.Length, AttachmentFormats.SniffLength)), content.Length);

    /// <summary>An 80-byte header, the triangle count and 50 bytes per triangle.</summary>
    private static byte[] BinaryStl(uint triangles)
    {
        var bytes = new byte[84 + (50 * (int)triangles)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80, 4), triangles);
        return bytes;
    }
}
