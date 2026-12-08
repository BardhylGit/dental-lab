using System.Security.Cryptography;

namespace DentalLab.Infrastructure.Settings;

/// <summary>Where persistent files live: <c>{DataRoot}/files</c>. Null when no data root is configured (Development only).</summary>
public sealed record FileStorageOptions(string? FilesRoot);

/// <summary>A validated logo image.</summary>
public sealed record LogoImage(string ContentType, string Extension);

/// <summary>A logo file written to the store.</summary>
public sealed record StoredLogo(string FileName, string ContentType, long SizeBytes, string Sha256);

/// <summary>
/// Write-once storage of the laboratory logo under <c>{DataRoot}/files/settings</c> (ADR 0001, T09).
/// Names are server-generated; client file names and paths are never used. A file is written to a
/// temporary name in the same folder, flushed, then renamed without overwriting, so a reader never
/// sees a partial file, and it is fully written before its database reference is committed. Files
/// are never overwritten or deleted by the application; replacing the logo writes a new file.
/// </summary>
public sealed class LogoStore(FileStorageOptions options)
{
    public const string Folder = "settings";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

    public bool IsConfigured => options.FilesRoot is not null;

    /// <summary>
    /// Identifies a PNG or JPEG image by its signature bytes (the declared content type and file
    /// name are not trusted). SVG and other formats are rejected.
    /// </summary>
    public static LogoImage? Identify(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(PngSignature))
        {
            return new LogoImage("image/png", ".png");
        }

        return header.StartsWith(JpegSignature) ? new LogoImage("image/jpeg", ".jpg") : null;
    }

    public async Task<StoredLogo> SaveAsync(byte[] content, LogoImage image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(image);

        var directory = Directory.CreateDirectory(FolderPath()).FullName;
        var fileName = "logo-" + Guid.NewGuid().ToString("N") + image.Extension;
        var temporary = Path.Combine(directory, fileName + ".tmp");
        var final = Path.Combine(directory, fileName);

        await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await stream.WriteAsync(content, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, final, overwrite: false);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content));
        return new StoredLogo(fileName, image.ContentType, content.LongLength, sha256);
    }

    /// <summary>Opens a stored logo for reading, or null when the file is missing.</summary>
    public Stream? Open(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        // Defence in depth: stored names are server-generated, never paths.
        if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            return null;
        }

        var path = Path.Combine(FolderPath(), fileName);
        return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true) : null;
    }

    private string FolderPath() =>
        Path.Combine(options.FilesRoot ?? throw new InvalidOperationException("No data root is configured for file storage."), Folder);
}
