using System.Security.Cryptography;
using DentalLab.Application.Orders;
using DentalLab.Infrastructure.Settings;

namespace DentalLab.Infrastructure.Orders;

/// <summary>Configurable attachment limits (<c>Attachments:MaxFileSizeBytes</c>, T18).</summary>
public sealed record AttachmentOptions(long MaxFileSizeBytes)
{
    /// <summary>The default per-file limit: 100 MiB (intraoral scans), D018.</summary>
    public const long DefaultMaxFileSizeBytes = 100L * 1024 * 1024;

    /// <summary>Room for the multipart boundaries and part headers around the file.</summary>
    public const long MultipartOverheadBytes = 1024 * 1024;

    /// <summary>The largest accepted request body: the file plus the multipart overhead.</summary>
    public long MaxRequestBytes => MaxFileSizeBytes + MultipartOverheadBytes;
}

/// <summary>
/// An upload written to a temporary file in the attachments folder, measured, hashed and checked, but
/// not yet published under its final name. Once <see cref="Published"/> is true the file may be
/// referenced by a committed record and is never deleted by the application.
/// </summary>
public sealed class StagedAttachment
{
    internal StagedAttachment(string temporaryPath, string finalPath, string storedName, string format, long sizeBytes, string sha256)
    {
        TemporaryPath = temporaryPath;
        FinalPath = finalPath;
        StoredName = storedName;
        Format = format;
        SizeBytes = sizeBytes;
        Sha256 = sha256;
    }

    internal string TemporaryPath { get; }

    internal string FinalPath { get; }

    public string StoredName { get; }

    public string Format { get; }

    public long SizeBytes { get; }

    public string Sha256 { get; }

    public bool Published { get; private set; }

    internal void MarkPublished() => Published = true;
}

/// <summary>Why an upload was not staged.</summary>
public enum StageFailure
{
    None,
    TooLarge,
    ContentInvalid,
}

/// <summary>
/// Write-once storage of order attachments under <c>{DataRoot}/files/attachments</c> (T18, ADR 0001/0005).
/// </summary>
/// <remarks>
/// <para>An upload streams into a temporary file (<c>{name}.tmp</c>, created new, in the same folder)
/// in bounded chunks: the size limit is enforced while reading (the request's Content-Length is not
/// trusted), the SHA-256 is computed on the way, and only the first <see cref="AttachmentFormats.SniffLength"/>
/// bytes are kept in memory for the content check. A rejected, cancelled or failed upload leaves no
/// file: the temporary file is deleted (it is never referenced).</para>
/// <para>Publishing renames the temporary file to its final, server-generated name without overwriting,
/// inside the database transaction that then commits the reference, so a record never points to a
/// partial or missing file. A published file is never deleted by the application, even when the commit
/// fails or its outcome is unknown: it may then be an unreferenced orphan, which is harmless and left to
/// a future maintenance job.</para>
/// </remarks>
public sealed class AttachmentStore(FileStorageOptions files, AttachmentOptions options)
{
    public const string Folder = "attachments";

    private const int ChunkSize = 81920;

    public bool IsConfigured => files.FilesRoot is not null;

    public long MaxFileSizeBytes => options.MaxFileSizeBytes;

    /// <summary>
    /// Streams <paramref name="content"/> into a temporary file and checks it against <paramref name="format"/>.
    /// Returns the staged upload, or the failure (the temporary file is then already deleted).
    /// </summary>
    public async Task<(StagedAttachment? Staged, StageFailure Failure)> StageAsync(Stream content, string format, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var directory = Directory.CreateDirectory(FolderPath()).FullName;
        var storedName = Guid.NewGuid().ToString("N") + AttachmentFormats.StoredExtension(format);
        var temporary = Path.Combine(directory, storedName + ".tmp");
        var final = Path.Combine(directory, storedName);

        var keep = false;
        try
        {
            var prefix = new byte[AttachmentFormats.SniffLength];
            var prefixLength = 0;
            long size = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[ChunkSize];

            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, ChunkSize, useAsync: true))
            {
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    size += read;
                    if (size > options.MaxFileSizeBytes)
                    {
                        return (null, StageFailure.TooLarge);
                    }

                    if (prefixLength < prefix.Length)
                    {
                        var copied = Math.Min(read, prefix.Length - prefixLength);
                        buffer.AsSpan(0, copied).CopyTo(prefix.AsSpan(prefixLength));
                        prefixLength += copied;
                    }

                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                await file.FlushAsync(cancellationToken);
                file.Flush(flushToDisk: true);
            }

            if (!AttachmentFormats.Matches(format, prefix.AsSpan(0, prefixLength), size))
            {
                return (null, StageFailure.ContentInvalid);
            }

            keep = true;
            var sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
            return (new StagedAttachment(temporary, final, storedName, format, size, sha256), StageFailure.None);
        }
        finally
        {
            if (!keep)
            {
                DeleteTemporary(temporary);
            }
        }
    }

    /// <summary>Renames the staged file to its final name (never overwriting). Call inside the transaction that commits its record.</summary>
    public static void Publish(StagedAttachment staged)
    {
        ArgumentNullException.ThrowIfNull(staged);
        File.Move(staged.TemporaryPath, staged.FinalPath, overwrite: false);
        staged.MarkPublished();
    }

    /// <summary>Deletes the temporary file of an upload that was not published; a published file is never touched.</summary>
    public static void DiscardTemporary(StagedAttachment staged)
    {
        ArgumentNullException.ThrowIfNull(staged);
        if (!staged.Published)
        {
            DeleteTemporary(staged.TemporaryPath);
        }
    }

    /// <summary>Opens a stored attachment for reading, or null when the file is missing.</summary>
    public Stream? Open(string storedName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storedName);

        // Defence in depth: stored names are server-generated, never paths.
        if (!string.Equals(Path.GetFileName(storedName), storedName, StringComparison.Ordinal) || storedName.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var path = Path.Combine(FolderPath(), storedName);
        return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, useAsync: true) : null;
    }

    private static void DeleteTemporary(string temporary)
    {
        try
        {
            File.Delete(temporary);
        }
        catch (IOException)
        {
            // Left for the maintenance job; a temporary file is never referenced.
        }
        catch (UnauthorizedAccessException)
        {
            // As above.
        }
    }

    private string FolderPath() =>
        Path.Combine(files.FilesRoot ?? throw new InvalidOperationException("No data root is configured for file storage."), Folder);
}
