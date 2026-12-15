using System.Security.Cryptography;
using DentalLab.Infrastructure.Settings;

namespace DentalLab.Infrastructure.Documents;

/// <summary>A published PDF file: its server-generated name, SHA-256 and size.</summary>
public sealed record StoredPdf(string StoredName, string Sha256, long SizeBytes);

/// <summary>
/// Write-once storage of generated PDFs under <c>{DataRoot}/files/documents</c>, separate from
/// attachments and the logo (T19, D024). Each document has exactly one possible final name
/// (<c>{pdfId:N}.pdf</c>), so two attempts can never publish two different files for it: the content
/// is written to a unique temporary file in the same folder, flushed, and moved to the final name only
/// if that name is still free (never overwritten). Published files are never changed or deleted by
/// the application; only unpublished temporary files are removed.
/// </summary>
public sealed class DocumentPdfStore(FileStorageOptions files)
{
    public const string Folder = "documents";
    public const string TemporarySuffix = ".tmp";

    private static readonly byte[] Header = "%PDF-"u8.ToArray();
    private static readonly byte[] Trailer = "%%EOF"u8.ToArray();

    public bool IsConfigured => files.FilesRoot is not null;

    /// <summary>The only final name a PDF row can ever have.</summary>
    public static string StoredNameFor(Guid pdfId) => pdfId.ToString("N") + ".pdf";

    /// <summary>Writes the content to a new temporary file (flushed to disk) and returns its path.</summary>
    public async Task<string> WriteTemporaryAsync(byte[] content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var directory = Directory.CreateDirectory(FolderPath()).FullName;
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".pdf" + TemporarySuffix);
        try
        {
            await using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await stream.WriteAsync(content, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            DeleteTemporary(temporary);
            throw;
        }

        return temporary;
    }

    /// <summary>
    /// Moves a temporary file to the final name without overwriting. False (and the temporary file is
    /// removed) when the final file already exists: another attempt published first.
    /// </summary>
    public bool TryPublish(string temporaryPath, string storedName)
    {
        var final = FinalPath(storedName);
        try
        {
            File.Move(temporaryPath, final, overwrite: false);
            return true;
        }
        catch (IOException) when (File.Exists(final))
        {
            DeleteTemporary(temporaryPath);
            return false;
        }
    }

    /// <summary>
    /// Describes a published file: null when it doesn't exist, or when it isn't a complete PDF (it then
    /// stays untouched for manual inspection; it is never replaced).
    /// </summary>
    public async Task<StoredPdf?> DescribeAsync(string storedName, CancellationToken cancellationToken)
    {
        var path = FinalPath(storedName);
        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        if (!await IsCompletePdfAsync(stream, cancellationToken))
        {
            return null;
        }

        stream.Position = 0;
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return new StoredPdf(storedName, Convert.ToHexStringLower(hash), stream.Length);
    }

    /// <summary>Whether a final file exists (complete or not).</summary>
    public bool Exists(string storedName) => File.Exists(FinalPath(storedName));

    /// <summary>Opens a published PDF for reading, or null when the file is missing.</summary>
    public Stream? Open(string storedName)
    {
        var path = FinalPath(storedName);
        return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true) : null;
    }

    /// <summary>Removes a temporary file; never a published one.</summary>
    public static void DeleteTemporary(string temporaryPath)
    {
        if (temporaryPath.EndsWith(TemporarySuffix, StringComparison.Ordinal) && File.Exists(temporaryPath))
        {
            File.Delete(temporaryPath);
        }
    }

    /// <summary>
    /// Removes temporary files left by an interrupted process (older than <paramref name="olderThan"/>,
    /// so a file another process is still writing is left alone). Returns how many were removed.
    /// </summary>
    public int DeleteStaleTemporaryFiles(DateTime olderThanUtc)
    {
        var directory = new DirectoryInfo(FolderPath());
        if (!directory.Exists)
        {
            return 0;
        }

        var removed = 0;
        foreach (var file in directory.EnumerateFiles("*" + TemporarySuffix))
        {
            if (file.LastWriteTimeUtc < olderThanUtc)
            {
                file.Delete();
                removed++;
            }
        }

        return removed;
    }

    private static async Task<bool> IsCompletePdfAsync(FileStream stream, CancellationToken cancellationToken)
    {
        if (stream.Length < Header.Length + Trailer.Length)
        {
            return false;
        }

        var start = new byte[Header.Length];
        await stream.ReadExactlyAsync(start, cancellationToken);

        // The trailer marker is within the last bytes (followed at most by an end-of-line).
        var tailLength = (int)Math.Min(stream.Length, 32);
        var tail = new byte[tailLength];
        stream.Position = stream.Length - tailLength;
        await stream.ReadExactlyAsync(tail, cancellationToken);
        return start.AsSpan().SequenceEqual(Header) && tail.AsSpan().IndexOf(Trailer) >= 0;
    }

    private string FinalPath(string storedName)
    {
        // Defence in depth: stored names are server-generated, never paths.
        if (!string.Equals(Path.GetFileName(storedName), storedName, StringComparison.Ordinal) || !storedName.EndsWith(".pdf", StringComparison.Ordinal))
        {
            throw new ArgumentException("Not a stored PDF name.", nameof(storedName));
        }

        return Path.Combine(FolderPath(), storedName);
    }

    private string FolderPath() =>
        Path.Combine(files.FilesRoot ?? throw new InvalidOperationException("No data root is configured for file storage."), Folder);
}
