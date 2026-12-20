namespace DentalLab.Application.Settings;

/// <summary>The scheduled operations that write a status file (T34, D031).</summary>
public static class OperationsTasks
{
    /// <summary>Nightly backup: database dump, then files into the restic repository.</summary>
    public const string Backup = "backup";

    /// <summary>Weekly repository maintenance: check, retention and prune.</summary>
    public const string Repository = "repository";

    /// <summary>Daily maintenance: log retention, disk space, certificates and orphan files.</summary>
    public const string Maintenance = "maintenance";

    /// <summary>Every task, in display order.</summary>
    public static readonly IReadOnlyList<string> All = [Backup, Repository, Maintenance];
}

/// <summary>The state of one task as shown to administrators.</summary>
public static class OperationsStates
{
    /// <summary>The last run succeeded recently and without warnings.</summary>
    public const string Ok = "ok";

    /// <summary>The last run succeeded recently with warnings (for example low disk space).</summary>
    public const string Warning = "warning";

    /// <summary>The last run failed.</summary>
    public const string Failed = "failed";

    /// <summary>No successful run within the expected interval (the task may not be running at all).</summary>
    public const string Overdue = "overdue";

    /// <summary>No status file yet: the task was never run or isn't registered.</summary>
    public const string Missing = "missing";

    /// <summary>The status file exists but can't be read or is invalid.</summary>
    public const string Unreadable = "unreadable";
}

/// <summary>The overall state of the operations alert.</summary>
public static class OperationsOverallStates
{
    /// <summary>Every task is <see cref="OperationsStates.Ok"/>.</summary>
    public const string Ok = "ok";

    /// <summary>At least one task has warnings, none needs action.</summary>
    public const string Warning = "warning";

    /// <summary>At least one task failed, is overdue, missing or unreadable.</summary>
    public const string Error = "error";
}

/// <summary>
/// The parsed content of <c>{DataRoot}/status/&lt;task&gt;.json</c>, written by the operations scripts.
/// It holds codes and times only, never messages, paths or secrets.
/// </summary>
public sealed record OperationsStatusFile(
    string Outcome,
    DateTime StartedAtUtc,
    DateTime FinishedAtUtc,
    string? Code,
    IReadOnlyList<string> Warnings,
    DateTime? LastSuccessAtUtc);

/// <summary>The state of one scheduled task.</summary>
public sealed record OperationsTaskStatus(
    string Task,
    string State,
    string? Code,
    IReadOnlyList<string> Warnings,
    DateTime? LastRunAtUtc,
    DateTime? LastSuccessAtUtc);

/// <summary>
/// <c>GET /api/settings/operations-status</c> (<c>Settings.Manage</c>): the administrators' alert for
/// backups and maintenance (D031). <see cref="Monitored"/> is false where no status is configured
/// (development, tests); then <see cref="Tasks"/> is empty.
/// </summary>
public sealed record OperationsStatusResponse(
    bool Monitored,
    string Overall,
    IReadOnlyList<OperationsTaskStatus> Tasks);

/// <summary>Pure evaluation of the status files (no I/O, no clock): the rules behind the alert.</summary>
public static class OperationsStatusRules
{
    /// <summary>
    /// The state of a task: <see cref="OperationsStates.Unreadable"/> for an invalid file,
    /// <see cref="OperationsStates.Missing"/> without a file, <see cref="OperationsStates.Failed"/> when the
    /// last run failed, <see cref="OperationsStates.Overdue"/> when the last success is older than
    /// <paramref name="maxAge"/> (or there was none), otherwise <see cref="OperationsStates.Warning"/> or
    /// <see cref="OperationsStates.Ok"/>.
    /// </summary>
    public static OperationsTaskStatus Evaluate(string task, OperationsStatusFile? file, bool unreadable, TimeSpan maxAge, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrEmpty(task);
        if (unreadable)
        {
            return new OperationsTaskStatus(task, OperationsStates.Unreadable, null, [], null, null);
        }

        if (file is null)
        {
            return new OperationsTaskStatus(task, OperationsStates.Missing, null, [], null, null);
        }

        string state;
        if (!string.Equals(file.Outcome, "succeeded", StringComparison.Ordinal))
        {
            state = OperationsStates.Failed;
        }
        else if (file.LastSuccessAtUtc is not { } lastSuccess || nowUtc - lastSuccess > maxAge)
        {
            state = OperationsStates.Overdue;
        }
        else
        {
            state = file.Warnings.Count > 0 ? OperationsStates.Warning : OperationsStates.Ok;
        }

        // A failed run that is also past the interval is still reported as failed (the cause is known).
        return new OperationsTaskStatus(task, state, state == OperationsStates.Failed ? file.Code : null, file.Warnings, file.FinishedAtUtc, file.LastSuccessAtUtc);
    }

    /// <summary>The overall state: error if any task needs action, warning if any has warnings, otherwise ok.</summary>
    public static string Overall(IEnumerable<OperationsTaskStatus> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var overall = OperationsOverallStates.Ok;
        foreach (var task in tasks)
        {
            if (task.State == OperationsStates.Ok)
            {
                continue;
            }

            if (task.State == OperationsStates.Warning)
            {
                overall = OperationsOverallStates.Warning;
                continue;
            }

            return OperationsOverallStates.Error;
        }

        return overall;
    }
}
