using System.Security.Cryptography;
using System.Text.Json;
using DentalLab.Application.Documents;
using DentalLab.Infrastructure.Persistence;
using DentalLab.Infrastructure.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DentalLab.Infrastructure.Documents;

/// <summary>Result of one generation request.</summary>
public enum PdfGenerationOutcome
{
    /// <summary>This call published and recorded the PDF (or recorded a file an interrupted attempt had published).</summary>
    Generated,

    /// <summary>The PDF had already been generated; nothing changed.</summary>
    AlreadyGenerated,

    /// <summary>Another attempt holds an unexpired claim.</summary>
    InProgress,

    /// <summary>The background recovery waits after an earlier failure (on-demand requests don't).</summary>
    RetryLater,

    /// <summary>This attempt failed; the failure is recorded and the PDF stays pending.</summary>
    Failed,

    NotFound,
}

/// <summary>A generated PDF opened for download (T21/T24 endpoints).</summary>
public sealed record DocumentPdfDownload(Stream Content, string FileName, string Sha256, long SizeBytes);

/// <summary>
/// Shared PDF lifecycle for issued quotations and invoices (T19, ADR 0004, D015, D024).
/// <list type="number">
/// <item>The issuing transaction (T20/T23) calls <see cref="Enqueue"/> after allocating the number: the
/// snapshot and template version are stored with the document and commit with it (Pending).</item>
/// <item>After the commit, <see cref="GenerateAsync"/> (on demand) or the recovery service
/// (<see cref="GenerateDueAsync"/>, at startup and periodically) takes the persistent claim with one
/// short UPDATE, renders from the stored snapshot without any transaction or lock, writes a temporary
/// file, publishes it to the document's single final name without overwriting, then records name,
/// SHA-256 and size with one short UPDATE that succeeds only while the claim is held.</item>
/// <item>A failure is recorded (reason code, retry time) and changes nothing else: the financial
/// document, its number and its snapshot stay as issued. A file published by an attempt that died
/// before recording it is adopted by the next attempt, never rendered again or replaced.</item>
/// </list>
/// </summary>
public sealed partial class DocumentPdfService(
    DentalLabDbContext db,
    DocumentPdfStore store,
    LogoStore logos,
    IPdfRenderer renderer,
    TimeProvider timeProvider,
    ILogger<DocumentPdfService> logger)
{
    /// <summary>How long a claim protects an attempt; an expired claim can be taken again.</summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(5);

    /// <summary>Longest wait of the background recovery after repeated failures.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    internal static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Adds the Pending PDF of an issued document to the caller's unit of work, to be saved in the
    /// issuing transaction (no number is allocated and nothing is rendered here).
    /// </summary>
    /// <exception cref="InvalidDocumentSnapshotException">For an inconsistent snapshot.</exception>
    public Guid Enqueue(Guid documentId, DocumentSnapshot snapshot)
    {
        DocumentSnapshotRules.Validate(snapshot);

        var pdf = new DocumentPdf
        {
            Id = Guid.NewGuid(),
            DocumentType = snapshot.DocumentType,
            DocumentId = documentId,
            DocumentNumber = snapshot.Number,
            TemplateVersion = PdfTemplates.Current,
            Snapshot = JsonSerializer.Serialize(snapshot, SnapshotJson),
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime,
        };
        db.Add(pdf);
        return pdf.Id;
    }

    /// <summary>
    /// Generates the PDF if it is still pending and no other attempt holds the claim. Safe to call any
    /// number of times and concurrently: at most one file is ever published per document.
    /// </summary>
    /// <param name="onDemand">A user is waiting (download): an earlier failure's retry delay is ignored.</param>
    public async Task<PdfGenerationOutcome> GenerateAsync(Guid pdfId, bool onDemand, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var token = Guid.NewGuid();
        var claimed = (await db.Database.SqlQuery<ClaimedPdf>(
            $"""
            UPDATE documents.document_pdfs
            SET "ClaimToken" = {token}, "ClaimedUntil" = {now + ClaimLease}, "Attempts" = "Attempts" + 1
            WHERE "Id" = {pdfId}
              AND "StoredName" IS NULL
              AND ("ClaimedUntil" IS NULL OR "ClaimedUntil" <= {now})
              AND ({onDemand} OR "RetryAfter" IS NULL OR "RetryAfter" <= {now})
            RETURNING "Id", "DocumentType", "TemplateVersion", "Snapshot", "Attempts"
            """).ToListAsync(cancellationToken)).SingleOrDefault();

        if (claimed is null)
        {
            return await UnclaimedOutcomeAsync(pdfId, now, cancellationToken);
        }

        var storedName = DocumentPdfStore.StoredNameFor(pdfId);
        string? temporary = null;
        try
        {
            // A previous attempt may have published the file and died before recording it: adopt it.
            var published = await store.DescribeAsync(storedName, cancellationToken);
            if (published is null && store.Exists(storedName))
            {
                LogIncompletePublishedFile(logger, pdfId);
                await RecordFailureAsync(claimed, token, "published_file_invalid", cancellationToken);
                return PdfGenerationOutcome.Failed;
            }

            if (published is not null)
            {
                LogAdopted(logger, pdfId, claimed.DocumentType);
            }
            else
            {
                var content = await RenderAsync(claimed, cancellationToken);
                temporary = await store.WriteTemporaryAsync(content, cancellationToken);
                if (!store.TryPublish(temporary, storedName))
                {
                    LogAdopted(logger, pdfId, claimed.DocumentType);
                }

                temporary = null;
                published = await store.DescribeAsync(storedName, cancellationToken)
                    ?? throw new IOException("The published PDF could not be read back.");
            }

            var recorded = await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE documents.document_pdfs
                SET "StoredName" = {published.StoredName}, "Sha256" = {published.Sha256}, "SizeBytes" = {published.SizeBytes},
                    "GeneratedAt" = {timeProvider.GetUtcNow().UtcDateTime},
                    "ClaimToken" = NULL, "ClaimedUntil" = NULL, "RetryAfter" = NULL, "LastFailure" = NULL
                WHERE "Id" = {pdfId} AND "ClaimToken" = {token} AND "StoredName" IS NULL
                """,
                cancellationToken);

            if (recorded == 1)
            {
                LogGenerated(logger, pdfId, claimed.DocumentType, claimed.Attempts);
                return PdfGenerationOutcome.Generated;
            }

            // The claim expired and another attempt took it: that attempt records the same published file.
            LogClaimLost(logger, pdfId);
            return PdfGenerationOutcome.InProgress;
        }
        catch (OperationCanceledException)
        {
            await ReleaseClaimAsync(pdfId, token);
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Whatever failed (snapshot, logo, the PDF library, the disk or the database), the issued
            // document is untouched. The reason is a code; exception messages are not stored or logged,
            // so no document content can leak through them. If even recording the failure fails, the
            // claim simply expires and the next attempt starts over (adopting any published file).
            var reason = exception switch
            {
                InvalidDocumentSnapshotException invalid => "snapshot:" + invalid.Reason,
                JsonException => "snapshot:unreadable",
                IOException or UnauthorizedAccessException => "storage_failed",
                System.Data.Common.DbException or DbUpdateException => "database_failed",
                _ => "render_failed",
            };
            LogFailed(logger, pdfId, claimed.DocumentType, claimed.Attempts, reason, exception.GetType().FullName);
            await RecordFailureAsync(claimed, token, reason, CancellationToken.None);
            return PdfGenerationOutcome.Failed;
        }
        finally
        {
            if (temporary is not null)
            {
                DocumentPdfStore.DeleteTemporary(temporary);
            }
        }
    }

    /// <summary>
    /// Background recovery: generates pending PDFs whose claim is free and whose retry time has come,
    /// oldest first. Returns how many this call generated.
    /// </summary>
    public async Task<int> GenerateDueAsync(int batchSize, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var due = await db.Set<DocumentPdf>()
            .AsNoTracking()
            .Where(pdf => pdf.StoredName == null
                && (pdf.ClaimedUntil == null || pdf.ClaimedUntil <= now)
                && (pdf.RetryAfter == null || pdf.RetryAfter <= now))
            .OrderBy(pdf => pdf.CreatedAt)
            .Select(pdf => pdf.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        var generated = 0;
        foreach (var id in due)
        {
            if (await GenerateAsync(id, onDemand: false, cancellationToken) == PdfGenerationOutcome.Generated)
            {
                generated++;
            }
        }

        return generated;
    }

    /// <summary>
    /// The PDF of a document for download: generated on demand when still pending (with the same claim
    /// as the recovery). Null when it doesn't exist, is still pending or its file is missing.
    /// </summary>
    public async Task<DocumentPdfDownload?> OpenAsync(string documentType, Guid documentId, CancellationToken cancellationToken)
    {
        var pdf = await FindAsync(documentType, documentId, cancellationToken);
        if (pdf is null)
        {
            return null;
        }

        if (pdf.StoredName is null)
        {
            await GenerateAsync(pdf.Id, onDemand: true, cancellationToken);
            pdf = await FindAsync(documentType, documentId, cancellationToken);
            if (pdf?.StoredName is null)
            {
                return null;
            }
        }

        var content = store.Open(pdf.StoredName);
        return content is null ? null : new DocumentPdfDownload(content, pdf.DocumentNumber + ".pdf", pdf.Sha256!, pdf.SizeBytes!.Value);
    }

    /// <summary>
    /// The laboratory part of a new snapshot, from the current settings (called by the issuing
    /// transaction only): the bank account of the document's currency, the current logo reference and
    /// the patient-reference print setting of the document type (D002, D015).
    /// </summary>
    public async Task<(LaboratorySnapshot Laboratory, bool PrintPatientReferences)> CaptureLaboratoryAsync(string documentType, string currency, CancellationToken cancellationToken)
    {
        var settings = await db.Set<LaboratorySettings>().AsNoTracking().SingleAsync(cancellationToken);
        var (bankName, iban, swift) = currency == Domain.Common.Currencies.Eur
            ? (settings.EurBankName, settings.EurIban, settings.EurSwift)
            : (settings.AllBankName, settings.AllIban, settings.AllSwift);

        var laboratory = new LaboratorySnapshot(
            settings.Name,
            settings.BusinessIdentifier,
            settings.Address,
            settings.Phone,
            settings.Email,
            settings.Website,
            string.IsNullOrWhiteSpace(iban) ? null : new BankAccountSnapshot(bankName, iban, swift),
            settings.LogoFileName is null || settings.LogoSha256 is null ? null : new LogoReference(settings.LogoFileName, settings.LogoSha256));

        var print = documentType == Domain.Documents.DocumentTypes.Quotation
            ? settings.PrintPatientReferenceOnQuotations
            : settings.PrintPatientReferenceOnInvoices;
        return (laboratory, print);
    }

    private Task<DocumentPdf?> FindAsync(string documentType, Guid documentId, CancellationToken cancellationToken) =>
        db.Set<DocumentPdf>().AsNoTracking().SingleOrDefaultAsync(pdf => pdf.DocumentType == documentType && pdf.DocumentId == documentId, cancellationToken);

    private async Task<byte[]> RenderAsync(ClaimedPdf claimed, CancellationToken cancellationToken)
    {
        var snapshot = JsonSerializer.Deserialize<DocumentSnapshot>(claimed.Snapshot, SnapshotJson)
            ?? throw new InvalidDocumentSnapshotException("empty");
        DocumentSnapshotRules.Validate(snapshot);

        byte[]? logo = null;
        if (snapshot.Laboratory.Logo is { } reference)
        {
            logo = await ReadLogoAsync(reference, cancellationToken);
        }

        return renderer.Render(snapshot, claimed.TemplateVersion, logo);
    }

    /// <summary>The snapshot's logo, only if the stored file still has the recorded hash.</summary>
    private async Task<byte[]> ReadLogoAsync(LogoReference reference, CancellationToken cancellationToken)
    {
        await using var stream = logos.Open(reference.FileName) ?? throw new InvalidDocumentSnapshotException("logo_missing");
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, cancellationToken);
        var bytes = copy.ToArray();
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), reference.Sha256, StringComparison.Ordinal))
        {
            throw new InvalidDocumentSnapshotException("logo_changed");
        }

        return bytes;
    }

    private async Task<PdfGenerationOutcome> UnclaimedOutcomeAsync(Guid pdfId, DateTime now, CancellationToken cancellationToken)
    {
        var state = await db.Set<DocumentPdf>()
            .AsNoTracking()
            .Where(pdf => pdf.Id == pdfId)
            .Select(pdf => new { pdf.StoredName, pdf.ClaimedUntil })
            .SingleOrDefaultAsync(cancellationToken);

        return state switch
        {
            null => PdfGenerationOutcome.NotFound,
            { StoredName: not null } => PdfGenerationOutcome.AlreadyGenerated,
            { ClaimedUntil: { } until } when until > now => PdfGenerationOutcome.InProgress,
            _ => PdfGenerationOutcome.RetryLater,
        };
    }

    private async Task RecordFailureAsync(ClaimedPdf claimed, Guid token, string reason, CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromMinutes(Math.Min(Math.Pow(2, Math.Min(claimed.Attempts - 1, 10)), MaxRetryDelay.TotalMinutes));
        var retryAfter = timeProvider.GetUtcNow().UtcDateTime + delay;
        var code = reason.Length <= DocumentPdfConfiguration.MaxFailureLength ? reason : reason[..DocumentPdfConfiguration.MaxFailureLength];
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE documents.document_pdfs
            SET "ClaimToken" = NULL, "ClaimedUntil" = NULL, "RetryAfter" = {retryAfter}, "LastFailure" = {code}
            WHERE "Id" = {claimed.Id} AND "ClaimToken" = {token}
            """,
            cancellationToken);
    }

    private async Task ReleaseClaimAsync(Guid pdfId, Guid token)
    {
        try
        {
            await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE documents.document_pdfs SET "ClaimToken" = NULL, "ClaimedUntil" = NULL
                WHERE "Id" = {pdfId} AND "ClaimToken" = {token}
                """,
                CancellationToken.None);
        }
        catch (Exception exception) when (exception is DbUpdateException or System.Data.Common.DbException or InvalidOperationException)
        {
            // The claim then simply expires after the lease.
        }
    }

    [LoggerMessage(EventId = 1901, Level = LogLevel.Information, Message = "PDF {PdfId} ({DocumentType}) generated on attempt {Attempt}.")]
    private static partial void LogGenerated(ILogger logger, Guid pdfId, string documentType, int attempt);

    [LoggerMessage(EventId = 1902, Level = LogLevel.Warning, Message = "PDF {PdfId} ({DocumentType}) attempt {Attempt} failed: {Reason} ({ExceptionType}). The document is unchanged; the PDF stays pending.")]
    private static partial void LogFailed(ILogger logger, Guid pdfId, string documentType, int attempt, string reason, string? exceptionType);

    [LoggerMessage(EventId = 1903, Level = LogLevel.Information, Message = "PDF {PdfId} ({DocumentType}): an already published file was recorded instead of rendering again.")]
    private static partial void LogAdopted(ILogger logger, Guid pdfId, string documentType);

    [LoggerMessage(EventId = 1904, Level = LogLevel.Error, Message = "PDF {PdfId}: the published file is incomplete; it is kept unchanged for inspection and not replaced.")]
    private static partial void LogIncompletePublishedFile(ILogger logger, Guid pdfId);

    [LoggerMessage(EventId = 1905, Level = LogLevel.Information, Message = "PDF {PdfId}: the claim expired before the result was recorded; the current claim holder records the published file.")]
    private static partial void LogClaimLost(ILogger logger, Guid pdfId);

    private sealed class ClaimedPdf
    {
        public Guid Id { get; set; }

        public string DocumentType { get; set; } = string.Empty;

        public int TemplateVersion { get; set; }

        public string Snapshot { get; set; } = string.Empty;

        public int Attempts { get; set; }
    }
}
