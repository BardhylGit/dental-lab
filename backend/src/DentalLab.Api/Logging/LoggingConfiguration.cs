using System.Globalization;
using DentalLab.Api.Configuration;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Serilog.AspNetCore;

namespace DentalLab.Api.Logging;

/// <summary>
/// Serilog setup: levels from the <c>Serilog</c> configuration section, structured console output,
/// an optional daily JSON log file under <c>{DataRoot}/logs</c> (<c>LogFile:Enabled</c>), correlation
/// ids from the log context and redaction of sensitive properties. Request bodies, headers, cookies
/// and query strings are never logged.
/// </summary>
public static class LoggingConfiguration
{
    public const string FileEnabledKey = "LogFile:Enabled";

    /// <summary>A log file rolls to a new one at this size (and at least daily).</summary>
    public const long FileSizeLimitBytes = 50L * 1024 * 1024;

    /// <summary>Most recent log files kept; older ones are deleted. Worst case on disk: 31 × 50 MB.</summary>
    public const int RetainedFileCount = 31;

    public static WebApplicationBuilder AddDentalLabLogging(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var writeToFile = builder.Configuration.GetValue<bool>(FileEnabledKey);
        var logDirectory = writeToFile
            ? Path.Combine(
                DataRootConfiguration.ResolveDataRoot(builder.Configuration, builder.Environment)
                    ?? throw new InvalidOperationException($"'{FileEnabledKey}' requires '{DataRootConfiguration.DataRootKey}'."),
                "logs")
            : null;

        // preserveStaticLogger: each host writes through its own logger instead of the process-wide
        // static Log.Logger, so nothing depends on global state (and parallel test hosts stay separate).
        builder.Services.AddSerilog(
            (services, logger) =>
        {
            logger
                .ReadFrom.Configuration(builder.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .Enrich.With<SensitiveDataRedactionEnricher>()
                .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture);

            if (logDirectory is not null)
            {
                logger.WriteTo.File(
                    new CompactJsonFormatter(),
                    Path.Combine(logDirectory, "api-.json"),
                    rollingInterval: RollingInterval.Day,
                    fileSizeLimitBytes: FileSizeLimitBytes,
                    rollOnFileSizeLimit: true,
                    retainedFileCountLimit: RetainedFileCount,
                    shared: true);
            }
        },
            preserveStaticLogger: true);

        return builder;
    }

    /// <summary>One summary event per request (method, path without query string, status, duration).</summary>
    public static void ConfigureRequestLogging(RequestLoggingOptions options, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(services);

        // Use this host's logger, not the static one.
        options.Logger = services.GetRequiredService<Serilog.ILogger>();

        options.GetLevel = (context, _, exception) =>
            exception is not null || context.Response.StatusCode >= StatusCodes.Status500InternalServerError
                ? LogEventLevel.Error
                : context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
                    ? LogEventLevel.Verbose
                    : LogEventLevel.Information;
    }
}
