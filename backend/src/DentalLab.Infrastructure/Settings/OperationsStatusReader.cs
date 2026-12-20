using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DentalLab.Application.Settings;
using Microsoft.Extensions.Logging;

namespace DentalLab.Infrastructure.Settings;

/// <summary>
/// Where the status files are and how old a task's last success may be (T34, D031). Without a
/// <see cref="StatusDirectory"/> the operations aren't monitored (development, tests).
/// </summary>
public sealed record OperationsStatusOptions(
    string? StatusDirectory,
    TimeSpan BackupMaxAge,
    TimeSpan RepositoryMaxAge,
    TimeSpan MaintenanceMaxAge)
{
    /// <summary>The nightly backup must have succeeded within 26 hours.</summary>
    public static readonly TimeSpan DefaultBackupMaxAge = TimeSpan.FromHours(26);

    /// <summary>The weekly repository maintenance must have succeeded within 8 days.</summary>
    public static readonly TimeSpan DefaultRepositoryMaxAge = TimeSpan.FromHours(192);

    /// <summary>The daily maintenance must have succeeded within 26 hours.</summary>
    public static readonly TimeSpan DefaultMaintenanceMaxAge = TimeSpan.FromHours(26);

    /// <summary>The allowed age for a task.</summary>
    public TimeSpan MaxAgeOf(string task) => task switch
    {
        OperationsTasks.Backup => BackupMaxAge,
        OperationsTasks.Repository => RepositoryMaxAge,
        OperationsTasks.Maintenance => MaintenanceMaxAge,
        _ => throw new ArgumentOutOfRangeException(nameof(task)),
    };
}

/// <summary>
/// Reads <c>{DataRoot}/status/&lt;task&gt;.json</c> written by the scheduled operations scripts and
/// evaluates them with <see cref="OperationsStatusRules"/>. The files are read-only here; a file that
/// is too large, not JSON or holds anything but codes and times is reported as unreadable. Nothing from
/// the files is logged.
/// </summary>
public sealed partial class OperationsStatusReader(OperationsStatusOptions options, TimeProvider timeProvider, ILogger<OperationsStatusReader> logger)
{
    /// <summary>Status files are a few hundred bytes; anything larger is rejected unread.</summary>
    public const long MaxFileBytes = 64 * 1024;

    private const int MaxWarnings = 20;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    [LoggerMessage(EventId = 3401, Level = LogLevel.Warning, Message = "The operations status file of task {Task} is unreadable.")]
    private static partial void LogUnreadable(ILogger logger, string task);

    /// <summary>True when a status directory is configured.</summary>
    public bool IsMonitored => options.StatusDirectory is not null;

    /// <summary>The evaluated status of every task (not monitored: an empty list).</summary>
    public async Task<OperationsStatusResponse> ReadAsync(CancellationToken cancellationToken)
    {
        if (options.StatusDirectory is not { } directory)
        {
            return new OperationsStatusResponse(false, OperationsOverallStates.Ok, []);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var tasks = new List<OperationsTaskStatus>(OperationsTasks.All.Count);
        foreach (var task in OperationsTasks.All)
        {
            var (file, unreadable) = await ReadFileAsync(Path.Combine(directory, task + ".json"), task, cancellationToken);
            if (unreadable)
            {
                LogUnreadable(logger, task);
            }

            tasks.Add(OperationsStatusRules.Evaluate(task, file, unreadable, options.MaxAgeOf(task), now));
        }

        return new OperationsStatusResponse(true, OperationsStatusRules.Overall(tasks), tasks);
    }

    private static async Task<(OperationsStatusFile? File, bool Unreadable)> ReadFileAsync(string path, string task, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return (null, false);
            }

            if (info.Length > MaxFileBytes)
            {
                return (null, true);
            }

            // The scripts replace the file atomically; FileShare.ReadWrite | Delete never blocks them.
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
            bytes = new byte[(int)Math.Min(stream.Length, MaxFileBytes)];
            await stream.ReadExactlyAsync(bytes, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return (null, false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, true);
        }

        var parsed = Parse(bytes, task);
        return parsed is null ? (null, true) : (parsed, false);
    }

    /// <summary>Parses and validates one status file; <c>null</c> when it is invalid.</summary>
    public static OperationsStatusFile? Parse(ReadOnlySpan<byte> utf8Json, string task)
    {
        // A UTF-8 byte order mark (a file edited by hand) is accepted.
        if (utf8Json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            utf8Json = utf8Json[3..];
        }

        try
        {
            using var document = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryGetString(root, "task", out var fileTask) || fileTask != task
                || !TryGetString(root, "outcome", out var outcome) || outcome is not ("succeeded" or "failed")
                || !TryGetTime(root, "startedAtUtc", required: true, out var started)
                || !TryGetTime(root, "finishedAtUtc", required: true, out var finished)
                || !TryGetTime(root, "lastSuccessAtUtc", required: false, out var lastSuccess))
            {
                return null;
            }

            string? code = null;
            if (root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind != JsonValueKind.Null)
            {
                if (codeElement.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(codeElement.GetString()!))
                {
                    return null;
                }

                code = codeElement.GetString();
            }

            var warnings = new List<string>();
            if (root.TryGetProperty("warnings", out var warningsElement) && warningsElement.ValueKind != JsonValueKind.Null)
            {
                if (warningsElement.ValueKind != JsonValueKind.Array || warningsElement.GetArrayLength() > MaxWarnings)
                {
                    return null;
                }

                foreach (var warning in warningsElement.EnumerateArray())
                {
                    if (warning.ValueKind != JsonValueKind.String || !CodePattern().IsMatch(warning.GetString()!))
                    {
                        return null;
                    }

                    warnings.Add(warning.GetString()!);
                }
            }

            return new OperationsStatusFile(outcome, started!.Value, finished!.Value, code, warnings.Distinct(StringComparer.Ordinal).ToList(), lastSuccess);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString()!;
        return true;
    }

    private static bool TryGetTime(JsonElement root, string name, bool required, out DateTime? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return !required;
        }

        if (element.ValueKind != JsonValueKind.String
            || !DateTime.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return false;
        }

        value = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        return true;
    }
}
