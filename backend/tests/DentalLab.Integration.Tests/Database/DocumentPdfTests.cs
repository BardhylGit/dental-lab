using System.Collections.Concurrent;
using System.Security.Cryptography;
using DentalLab.Api.Configuration;
using DentalLab.Api.Documents;
using DentalLab.Application.Documents;
using DentalLab.Domain.Documents;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Persistence;
using DentalLab.Infrastructure.Settings;
using DentalLab.Integration.Tests.Api;
using DentalLab.Integration.Tests.Documents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The shared PDF lifecycle (T19, ADR 0004, D024) against real PostgreSQL and an isolated data root:
/// the Pending PDF commits with the issuing transaction, generation renders from the stored snapshot
/// only, publishes one write-once file and records its SHA-256 only while holding the persistent claim,
/// concurrent or expired attempts can't publish conflicting files, an interrupted attempt is recovered
/// after its lease expires, and a failure changes neither the document nor its snapshot.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class DocumentPdfTests(PostgresServerFixture server) : IAsyncLifetime
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "dentallab-pdf-" + Guid.NewGuid().ToString("N"));
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero));
    private readonly ListLogger _logger = new();
    private readonly MigraDocPdfRenderer _renderer = new();
    private TestDatabase? _database;
    private DocumentPdfStore? _store;
    private LogoStore? _logos;

    private TestDatabase Database => _database!;

    private string DocumentsFolder => Path.Combine(_dataRoot, "files", DocumentPdfStore.Folder);

    public async Task InitializeAsync()
    {
        _database = await server.CreateDatabaseAsync();
        await _database.MigrateAsync();
        var files = new FileStorageOptions(Path.Combine(_dataRoot, "files"));
        _store = new DocumentPdfStore(files);
        _logos = new LogoStore(files);
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        if (Directory.Exists(_dataRoot))
        {
            Directory.Delete(_dataRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AnIssuedDocumentsPdfCommitsWithItAndIsGeneratedOnceFromItsSnapshot()
    {
        var (pdfId, documentId, number) = await IssueAsync(DocumentTypes.Quotation, snapshot => snapshot);
        Assert.Equal("QUO-2026-00001", number);
        Assert.Null(await Database.ScalarAsync<string>($"SELECT \"StoredName\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Equal(PdfTemplates.Current, await Database.ScalarAsync<int>($"SELECT \"TemplateVersion\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));

        await using (var db = Database.CreateContext())
        {
            Assert.Equal(PdfGenerationOutcome.Generated, await Service(db).GenerateAsync(pdfId, onDemand: false, CancellationToken.None));
        }

        var file = Path.Combine(DocumentsFolder, pdfId.ToString("N") + ".pdf");
        var bytes = await File.ReadAllBytesAsync(file);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), await Database.ScalarAsync<string>($"SELECT \"Sha256\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Equal(bytes.LongLength, await Database.ScalarAsync<long>($"SELECT \"SizeBytes\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Equal([pdfId.ToString("N") + ".pdf"], Directory.GetFiles(DocumentsFolder).Select(Path.GetFileName)); // no temporary files left
        var text = PdfTestData.AllText(bytes);
        Assert.Contains(number, text, StringComparison.Ordinal);
        Assert.Contains("Totali (ALL) 64 500 ALL", text, StringComparison.Ordinal);

        // Generating again never renders or writes again; the original stays byte for byte.
        var written = File.GetLastWriteTimeUtc(file);
        await using (var db = Database.CreateContext())
        {
            Assert.Equal(PdfGenerationOutcome.AlreadyGenerated, await Service(db).GenerateAsync(pdfId, onDemand: true, CancellationToken.None));
            Assert.Equal(0, await Service(db).GenerateDueAsync(10, CancellationToken.None));

            var download = await Service(db).OpenAsync(DocumentTypes.Quotation, documentId, CancellationToken.None);
            Assert.NotNull(download);
            await using var content = download!.Content;
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy);
            Assert.Equal(bytes, copy.ToArray());
            Assert.Equal(number + ".pdf", download.FileName);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), download.Sha256);
        }

        Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        Assert.Equal(1, await Database.ScalarAsync<int>($"SELECT \"Attempts\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
    }

    [Fact]
    public async Task ARolledBackIssuanceLeavesNoPdfAndConsumesNoNumber()
    {
        await using (var db = Database.CreateContext())
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var number = await new DocumentNumberAllocator(db, _clock).AllocateAsync(DocumentTypes.Invoice, CancellationToken.None);
            Service(db).Enqueue(Guid.NewGuid(), PdfTestData.InvoiceInEur(3) with { Number = number });
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        var (_, _, next) = await IssueAsync(DocumentTypes.Invoice, snapshot => snapshot);
        Assert.Equal("INV-2026-00001", next); // gap-free: the rolled-back number is reused

        await using var context = Database.CreateContext();
        Assert.Throws<InvalidDocumentSnapshotException>(() => Service(context).Enqueue(Guid.NewGuid(), PdfTestData.QuotationInAll() with { Total = 1 }));
    }

    [Fact]
    public async Task TheDatabaseKeepsTheSnapshotAndARecordedFileImmutable()
    {
        var (pdfId, _, _) = await IssueAsync(DocumentTypes.Quotation, snapshot => snapshot);

        foreach (var change in new[]
        {
            "UPDATE documents.document_pdfs SET \"Snapshot\" = '{}'::jsonb",
            "UPDATE documents.document_pdfs SET \"DocumentNumber\" = 'QUO-2026-00099'",
            "UPDATE documents.document_pdfs SET \"TemplateVersion\" = 2",
            "UPDATE documents.document_pdfs SET \"DocumentId\" = gen_random_uuid()",
            "DELETE FROM documents.document_pdfs",
            "TRUNCATE documents.document_pdfs CASCADE", // reaches the trigger even past the quotations FK (T20)
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(change));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
        }

        // Since T20 a plain TRUNCATE is already refused by the referencing quotations foreign key.
        var truncate = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync("TRUNCATE documents.document_pdfs"));
        Assert.Equal(PostgresErrorCodes.FeatureNotSupported, truncate.SqlState);

        // Generation state may change until the file is recorded; the recorded file never changes.
        await Database.ExecuteAsync("UPDATE documents.document_pdfs SET \"Attempts\" = 0");
        await using (var db = Database.CreateContext())
        {
            Assert.Equal(PdfGenerationOutcome.Generated, await Service(db).GenerateAsync(pdfId, onDemand: false, CancellationToken.None));
        }

        foreach (var change in new[]
        {
            $"UPDATE documents.document_pdfs SET \"Sha256\" = '{new string('a', 64)}'",
            "UPDATE documents.document_pdfs SET \"StoredName\" = NULL, \"Sha256\" = NULL, \"SizeBytes\" = NULL, \"GeneratedAt\" = NULL",
            $"UPDATE documents.document_pdfs SET \"StoredName\" = '{Guid.NewGuid():N}.pdf'",
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(change));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
        }

        // The constraints reject an inconsistent file record or claim.
        var (other, _, _) = await IssueAsync(DocumentTypes.Quotation, snapshot => snapshot);
        var check = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync($"UPDATE documents.document_pdfs SET \"StoredName\" = 'x.pdf' WHERE \"Id\" = '{other}'"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, check.SqlState);
        check = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync($"UPDATE documents.document_pdfs SET \"ClaimToken\" = gen_random_uuid() WHERE \"Id\" = '{other}'"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, check.SqlState);
    }

    [Fact]
    public async Task ConcurrentAttemptsRecordExactlyOnePublishedFile()
    {
        var (pdfId, _, _) = await IssueAsync(DocumentTypes.Invoice, snapshot => snapshot);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var db = Database.CreateContext();
            return await Service(db).GenerateAsync(pdfId, onDemand: true, CancellationToken.None);
        }));

        Assert.Single(outcomes, outcome => outcome == PdfGenerationOutcome.Generated);
        Assert.All(outcomes, outcome => Assert.Contains(outcome, new[] { PdfGenerationOutcome.Generated, PdfGenerationOutcome.InProgress, PdfGenerationOutcome.AlreadyGenerated }));
        var file = Assert.Single(Directory.GetFiles(DocumentsFolder));
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(file))),
            await Database.ScalarAsync<string>($"SELECT \"Sha256\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
    }

    [Fact]
    public async Task AnAttemptWhoseClaimExpiredCanNotReplaceTheFileOfTheNextAttempt()
    {
        var (pdfId, _, _) = await IssueAsync(DocumentTypes.Quotation, snapshot => snapshot);
        var slow = new GatedRenderer(_renderer);

        // Attempt A claims and blocks while rendering, far beyond its lease.
        var first = Task.Run(async () =>
        {
            await using var db = Database.CreateContext();
            return await Service(db, slow).GenerateAsync(pdfId, onDemand: false, CancellationToken.None);
        });
        await slow.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _clock.Advance(DocumentPdfService.ClaimLease + TimeSpan.FromSeconds(1));

        // Attempt B takes the expired claim, publishes and records the file.
        await using (var db = Database.CreateContext())
        {
            Assert.Equal(PdfGenerationOutcome.Generated, await Service(db).GenerateAsync(pdfId, onDemand: false, CancellationToken.None));
        }

        var recorded = await File.ReadAllBytesAsync(Path.Combine(DocumentsFolder, pdfId.ToString("N") + ".pdf"));

        // A finishes: it may neither overwrite B's file nor record anything.
        slow.Release.SetResult();
        Assert.Equal(PdfGenerationOutcome.InProgress, await first);
        Assert.Equal(recorded, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder))));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(recorded)), await Database.ScalarAsync<string>($"SELECT \"Sha256\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
    }

    [Fact]
    public async Task AFileAnInterruptedAttemptPublishedIsAdoptedAfterTheLeaseExpires()
    {
        var (pdfId, _, _) = await IssueAsync(DocumentTypes.Invoice, snapshot => snapshot);

        // A process claimed, rendered and published, then died before recording the file.
        var published = _renderer.Render(PdfTestData.InvoiceInEur(3) with { Number = "INV-2026-00001" }, PdfTemplates.Current, logo: null);
        Directory.CreateDirectory(DocumentsFolder);
        await File.WriteAllBytesAsync(Path.Combine(DocumentsFolder, pdfId.ToString("N") + ".pdf"), published);
        await ClaimAsDeadProcessAsync(pdfId);

        // Its leftover temporary file is removed only once it is stale.
        var staleTemporary = Path.Combine(DocumentsFolder, Guid.NewGuid().ToString("N") + ".pdf.tmp");
        var freshTemporary = Path.Combine(DocumentsFolder, Guid.NewGuid().ToString("N") + ".pdf.tmp");
        await File.WriteAllBytesAsync(staleTemporary, [1, 2, 3]);
        await File.WriteAllBytesAsync(freshTemporary, [4, 5, 6]);
        File.SetLastWriteTimeUtc(staleTemporary, DateTime.UtcNow - TimeSpan.FromHours(2));
        Assert.Equal(1, _store!.DeleteStaleTemporaryFiles(DateTime.UtcNow - DocumentPdfRecoveryService.StaleTemporaryAge));
        Assert.False(File.Exists(staleTemporary));
        Assert.True(File.Exists(freshTemporary));
        File.Delete(freshTemporary);

        await using (var db = Database.CreateContext())
        {
            Assert.Equal(0, await Service(db).GenerateDueAsync(10, CancellationToken.None)); // the claim is still valid
            Assert.Equal(PdfGenerationOutcome.InProgress, await Service(db).GenerateAsync(pdfId, onDemand: true, CancellationToken.None));

            _clock.Advance(DocumentPdfService.ClaimLease);
            Assert.Equal(1, await Service(db).GenerateDueAsync(10, CancellationToken.None));
        }

        // Recorded as published: not rendered again, not replaced.
        Assert.Equal(published, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder))));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(published)), await Database.ScalarAsync<string>($"SELECT \"Sha256\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Contains(_logger.Messages, message => message.Contains("already published file was recorded", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnIncompleteFileUnderTheFinalNameNeverBecomesTheOfficialPdf()
    {
        var (pdfId, documentId, _) = await IssueAsync(DocumentTypes.Invoice, snapshot => snapshot);

        // A truncated file under the final name (not produced by the service, which only moves complete files).
        var complete = _renderer.Render(PdfTestData.InvoiceInEur(3) with { Number = "INV-2026-00001" }, PdfTemplates.Current, logo: null);
        var truncated = complete[..(complete.Length / 2)];
        Directory.CreateDirectory(DocumentsFolder);
        var final = Path.Combine(DocumentsFolder, pdfId.ToString("N") + ".pdf");
        await File.WriteAllBytesAsync(final, truncated);

        await using (var db = Database.CreateContext())
        {
            Assert.Equal(PdfGenerationOutcome.Failed, await Service(db).GenerateAsync(pdfId, onDemand: false, CancellationToken.None));
            Assert.Null(await Service(db).OpenAsync(DocumentTypes.Invoice, documentId, CancellationToken.None)); // on demand: still not served
        }

        // Neither recorded nor replaced: kept as it was for inspection.
        Assert.Equal("published_file_invalid", await Database.ScalarAsync<string>($"SELECT \"LastFailure\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Null(await Database.ScalarAsync<string>($"SELECT \"StoredName\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Equal(truncated, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder))));
    }

    [Fact]
    public async Task AnAttemptInterruptedBeforePublishingIsRenderedAgainAfterTheLeaseExpires()
    {
        var (pdfId, _, number) = await IssueAsync(DocumentTypes.Quotation, snapshot => snapshot);
        await ClaimAsDeadProcessAsync(pdfId);

        _clock.Advance(DocumentPdfService.ClaimLease + TimeSpan.FromSeconds(1));
        await using (var db = Database.CreateContext())
        {
            Assert.Equal(1, await Service(db).GenerateDueAsync(10, CancellationToken.None));
        }

        var file = Assert.Single(Directory.GetFiles(DocumentsFolder));
        Assert.Contains(number, PdfTestData.AllText(await File.ReadAllBytesAsync(file)), StringComparison.Ordinal);
        Assert.Equal(2, await Database.ScalarAsync<int>($"SELECT \"Attempts\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
    }

    [Fact]
    public async Task ARenderingFailureChangesNothingIsRecordedSafelyAndIsRetried()
    {
        var (pdfId, documentId, _) = await IssueAsync(DocumentTypes.Quotation, snapshot => snapshot);
        var snapshotBefore = await Database.ScalarAsync<string>($"SELECT \"Snapshot\"::text FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'");
        var sequenceBefore = await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'");
        var failing = new FailingRenderer(_renderer, failures: 2);

        await using (var db = Database.CreateContext())
        {
            Assert.Equal(PdfGenerationOutcome.Failed, await Service(db, failing).GenerateAsync(pdfId, onDemand: false, CancellationToken.None));
        }

        Assert.Equal("render_failed", await Database.ScalarAsync<string>($"SELECT \"LastFailure\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Null(await Database.ScalarAsync<string>($"SELECT \"StoredName\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Null(await Database.ScalarAsync<Guid?>($"SELECT \"ClaimToken\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Equal(snapshotBefore, await Database.ScalarAsync<string>($"SELECT \"Snapshot\"::text FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Equal(sequenceBefore, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.False(Directory.Exists(DocumentsFolder) && Directory.EnumerateFiles(DocumentsFolder).Any()); // no partial or temporary file

        // The background waits for the retry time; the failure message and logs carry no document content.
        await using (var db = Database.CreateContext())
        {
            Assert.Equal(0, await Service(db, failing).GenerateDueAsync(10, CancellationToken.None));
            Assert.Equal(PdfGenerationOutcome.RetryLater, await Service(db, failing).GenerateAsync(pdfId, onDemand: false, CancellationToken.None));

            _clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(0, await Service(db, failing).GenerateDueAsync(10, CancellationToken.None)); // second failure (2 min delay now)
            Assert.Equal(2, await Database.ScalarAsync<int>($"SELECT \"Attempts\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));

            // A user waiting for the download doesn't wait for the retry time.
            var download = await Service(db, failing).OpenAsync(DocumentTypes.Quotation, documentId, CancellationToken.None);
            Assert.NotNull(download);
            await download!.Content.DisposeAsync();
        }

        Assert.Null(await Database.ScalarAsync<string>($"SELECT \"LastFailure\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.Single(Directory.GetFiles(DocumentsFolder));
        Assert.All(_logger.Messages, message =>
        {
            Assert.DoesNotContain(PdfTestData.PatientMarker, message, StringComparison.Ordinal);
            Assert.DoesNotContain("Klinika", message, StringComparison.Ordinal);
            Assert.DoesNotContain(FailingRenderer.SecretMessage, message, StringComparison.Ordinal);
        });
        Assert.Contains(_logger.Messages, message => message.Contains("render_failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheLogoOfTheSnapshotIsUsedEvenAfterTheSettingsLogoChanges()
    {
        var original = PdfTestData.Png(60, 20, 0x10, 0x20, 0x30);
        await SetSettingsLogoAsync(original);

        LaboratorySnapshot laboratory;
        bool print;
        await using (var db = Database.CreateContext())
        {
            (laboratory, print) = await Service(db).CaptureLaboratoryAsync(DocumentTypes.Invoice, "EUR", CancellationToken.None);
        }

        Assert.NotNull(laboratory.Logo);
        Assert.False(print); // the invoice setting is off by default (D002)
        var (pdfId, _, _) = await IssueAsync(DocumentTypes.Invoice, snapshot => snapshot with { Laboratory = laboratory });

        // The laboratory uploads a new logo after issuance.
        await SetSettingsLogoAsync(PdfTestData.Png(80, 20, 0xF0, 0x00, 0x00));

        var spy = new SpyRenderer(_renderer);
        await using (var db = Database.CreateContext())
        {
            Assert.Equal(PdfGenerationOutcome.Generated, await Service(db, spy).GenerateAsync(pdfId, onDemand: false, CancellationToken.None));
        }

        Assert.Equal(original, spy.Logo);
        using var document = UglyToad.PdfPig.PdfDocument.Open(await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder))));
        Assert.Equal(60, Assert.Single(document.GetPage(1).GetImages()).WidthInSamples);
    }

    [Fact]
    public async Task ALogoFileWhoseContentNoLongerMatchesItsHashIsNeverPrinted()
    {
        var logo = PdfTestData.Png(60, 20, 0x10, 0x20, 0x30);
        var fileName = await SetSettingsLogoAsync(logo);
        LaboratorySnapshot laboratory;
        await using (var db = Database.CreateContext())
        {
            (laboratory, _) = await Service(db).CaptureLaboratoryAsync(DocumentTypes.Quotation, "ALL", CancellationToken.None);
        }

        var (pdfId, _, _) = await IssueAsync(DocumentTypes.Quotation, snapshot => snapshot with { Laboratory = laboratory });
        await File.WriteAllBytesAsync(Path.Combine(_dataRoot, "files", LogoStore.Folder, fileName), PdfTestData.Png(60, 20, 0xFF, 0xFF, 0xFF));

        await using (var db = Database.CreateContext())
        {
            Assert.Equal(PdfGenerationOutcome.Failed, await Service(db).GenerateAsync(pdfId, onDemand: false, CancellationToken.None));
        }

        Assert.Equal("snapshot:logo_changed", await Database.ScalarAsync<string>($"SELECT \"LastFailure\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'"));
        Assert.False(Directory.Exists(DocumentsFolder) && Directory.EnumerateFiles(DocumentsFolder).Any());
    }

    [Fact]
    public async Task TheApiRecoversPendingPdfsAtStartup()
    {
        var (pdfId, _, _) = await IssueAsync(DocumentTypes.Invoice, snapshot => snapshot);

        using var factory = new TestApiFactory(
            Database.ConnectionString,
            _dataRoot,
            settings: new Dictionary<string, string?>
            {
                [CorsConfiguration.AllowedOriginsKey + ":0"] = TestApiFactory.TrustedOrigin,
                [DocumentsConfiguration.RecoveryEnabledKey] = "true",
            });
        _ = factory.Services; // starts the host and its recovery service

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        string? storedName = null;
        while (storedName is null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
            storedName = await Database.ScalarAsync<string>($"SELECT \"StoredName\" FROM documents.document_pdfs WHERE \"Id\" = '{pdfId}'");
        }

        Assert.Equal(pdfId.ToString("N") + ".pdf", storedName);
        Assert.True(File.Exists(Path.Combine(DocumentsFolder, storedName!)));
        Assert.NotNull(factory.Services.GetRequiredService<DocumentPdfRecoveryService>());
    }

    private DocumentPdfService Service(DentalLabDbContext db, IPdfRenderer? renderer = null) =>
        new(db, _store!, _logos!, renderer ?? _renderer, _clock, _logger);

    /// <summary>Issues a document like T20/T23 will: number, snapshot and Pending PDF in one transaction.</summary>
    private async Task<(Guid PdfId, Guid DocumentId, string Number)> IssueAsync(string documentType, Func<DocumentSnapshot, DocumentSnapshot> adjust)
    {
        await using var db = Database.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var number = await new DocumentNumberAllocator(db, _clock).AllocateAsync(documentType, CancellationToken.None);
        var snapshot = documentType == DocumentTypes.Quotation ? PdfTestData.QuotationInAll() : PdfTestData.InvoiceInEur(3);
        var documentId = Guid.NewGuid();
        var pdfId = Service(db).Enqueue(documentId, adjust(snapshot with { Number = number }));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return (pdfId, documentId, number);
    }

    private Task ClaimAsDeadProcessAsync(Guid pdfId) =>
        Database.ExecuteAsync(
            $"UPDATE documents.document_pdfs SET \"ClaimToken\" = gen_random_uuid(), \"ClaimedUntil\" = '{(_clock.GetUtcNow() + DocumentPdfService.ClaimLease).UtcDateTime:O}', \"Attempts\" = 1 WHERE \"Id\" = '{pdfId}'");

    private async Task<string> SetSettingsLogoAsync(byte[] png)
    {
        var image = LogoStore.Identify(png)!;
        var stored = await _logos!.SaveAsync(png, image, CancellationToken.None);
        await Database.ExecuteAsync(
            $"UPDATE settings.laboratory_settings SET \"Name\" = 'Laboratori', \"LogoFileName\" = '{stored.FileName}', \"LogoContentType\" = '{stored.ContentType}', \"LogoSizeBytes\" = {stored.SizeBytes}, \"LogoSha256\" = '{stored.Sha256}', \"LogoUploadedAt\" = now()");
        return stored.FileName;
    }

    /// <summary>Collects formatted log messages, including exception text, to check what is logged.</summary>
    private sealed class ListLogger : ILogger<DocumentPdfService>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Enqueue(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
    }

    /// <summary>Throws for the first calls, with document content in the exception message.</summary>
    private sealed class FailingRenderer(IPdfRenderer inner, int failures) : IPdfRenderer
    {
        public const string SecretMessage = "content leaked: " + PdfTestData.PatientMarker;

        private int _remaining = failures;

        public byte[] Render(DocumentSnapshot snapshot, int templateVersion, byte[]? logo) =>
            Interlocked.Decrement(ref _remaining) >= 0
                ? throw new InvalidOperationException(SecretMessage + " " + snapshot.Customer.Name)
                : inner.Render(snapshot, templateVersion, logo);
    }

    /// <summary>Blocks the first rendering until released.</summary>
    private sealed class GatedRenderer(IPdfRenderer inner) : IPdfRenderer
    {
        private int _calls;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public byte[] Render(DocumentSnapshot snapshot, int templateVersion, byte[]? logo)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                Entered.SetResult();
                Release.Task.Wait(TimeSpan.FromSeconds(60));
            }

            return inner.Render(snapshot, templateVersion, logo);
        }
    }

    /// <summary>Records the logo bytes the service passes to the renderer.</summary>
    private sealed class SpyRenderer(IPdfRenderer inner) : IPdfRenderer
    {
        public byte[]? Logo { get; private set; }

        public byte[] Render(DocumentSnapshot snapshot, int templateVersion, byte[]? logo)
        {
            Logo = logo;
            return inner.Render(snapshot, templateVersion, logo);
        }
    }
}
