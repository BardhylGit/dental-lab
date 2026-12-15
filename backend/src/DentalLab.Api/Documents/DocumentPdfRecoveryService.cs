using DentalLab.Application.Documents;
using DentalLab.Infrastructure.Documents;

namespace DentalLab.Api.Documents;

/// <summary>Settings of the PDF recovery loop (<c>Documents:PdfRecovery</c>).</summary>
public sealed record PdfRecoveryOptions(bool Enabled, TimeSpan Interval, int BatchSize);

/// <summary>
/// Recovers pending PDFs at startup and then periodically (T19, ADR 0004): after a crash, an
/// application-pool recycle or a rendering failure, every issued document whose PDF isn't recorded
/// yet is generated through the same persistent claim as on-demand generation. It runs inside the
/// API process (no separate worker, no job framework) and never stops the host: errors are logged
/// and retried on the next cycle. At startup it also removes temporary files an interrupted process
/// left behind (never a published file).
/// </summary>
public sealed partial class DocumentPdfRecoveryService(
    IServiceScopeFactory scopes,
    DocumentPdfStore store,
    PdfRecoveryOptions options,
    TimeProvider timeProvider,
    ILogger<DocumentPdfRecoveryService> logger) : BackgroundService
{
    /// <summary>Temporary files older than this belong to no running attempt (longer than a claim lease).</summary>
    public static readonly TimeSpan StaleTemporaryAge = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled || !store.IsConfigured)
        {
            LogDisabled(logger);
            return;
        }

        // Let the host finish starting before touching the database or the disk.
        await Task.Yield();

        try
        {
            var removed = store.DeleteStaleTemporaryFiles(timeProvider.GetUtcNow().UtcDateTime - StaleTemporaryAge);
            if (removed > 0)
            {
                LogTemporaryFilesRemoved(logger, removed);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogCycleFailed(logger, exception.GetType().FullName);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunCycleAsync(stoppingToken);

            try
            {
                await Task.Delay(options.Interval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One recovery pass; failures are logged, never thrown (the host keeps running).</summary>
    public async Task RunCycleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var pdfs = scope.ServiceProvider.GetRequiredService<DocumentPdfService>();
            var generated = await pdfs.GenerateDueAsync(options.BatchSize, cancellationToken);
            if (generated > 0)
            {
                LogRecovered(logger, generated);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogCycleFailed(logger, exception.GetType().FullName);
        }
    }

    [LoggerMessage(EventId = 1910, Level = LogLevel.Information, Message = "PDF recovery is disabled or no data root is configured.")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(EventId = 1911, Level = LogLevel.Information, Message = "PDF recovery generated {Count} pending PDF(s).")]
    private static partial void LogRecovered(ILogger logger, int count);

    [LoggerMessage(EventId = 1912, Level = LogLevel.Warning, Message = "PDF recovery cycle failed ({ExceptionType}); it is retried on the next cycle.")]
    private static partial void LogCycleFailed(ILogger logger, string? exceptionType);

    [LoggerMessage(EventId = 1913, Level = LogLevel.Information, Message = "PDF recovery removed {Count} stale temporary file(s).")]
    private static partial void LogTemporaryFilesRemoved(ILogger logger, int count);
}

public static class DocumentsConfiguration
{
    public const string RecoveryEnabledKey = "Documents:PdfRecovery:Enabled";
    public const string RecoveryIntervalKey = "Documents:PdfRecovery:IntervalSeconds";

    /// <summary>
    /// Registers the shared document infrastructure (T19): the MigraDoc renderer, the PDF store under
    /// <c>{DataRoot}/files/documents</c>, the PDF service and the recovery loop (enabled by default,
    /// every 120 seconds). Requires <c>AddDentalLabSettings</c> (file storage and logo store).
    /// </summary>
    public static IServiceCollection AddDentalLabDocuments(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var interval = configuration.GetValue(RecoveryIntervalKey, 120);
        if (interval is < 5 or > 86_400)
        {
            throw new InvalidOperationException($"'{RecoveryIntervalKey}' must be between 5 and 86400 seconds.");
        }

        services.AddSingleton(new PdfRecoveryOptions(configuration.GetValue(RecoveryEnabledKey, true), TimeSpan.FromSeconds(interval), BatchSize: 20));
        services.AddSingleton<IPdfRenderer, MigraDocPdfRenderer>();
        services.AddSingleton<DocumentPdfStore>();
        services.AddScoped<DocumentPdfService>();
        services.AddSingleton<DocumentPdfRecoveryService>();
        services.AddHostedService(provider => provider.GetRequiredService<DocumentPdfRecoveryService>());
        return services;
    }
}
