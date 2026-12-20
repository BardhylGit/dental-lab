using DentalLab.Application.Settings;

namespace DentalLab.Application.Tests.Settings;

/// <summary>The rules of the administrators' operations alert (T34, D031).</summary>
public sealed class OperationsStatusRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Day = TimeSpan.FromHours(26);

    private static OperationsStatusFile File(string outcome, DateTime? lastSuccess, string? code = null, params string[] warnings) =>
        new(outcome, Now.AddHours(-2), Now.AddHours(-1), code, warnings, lastSuccess);

    [Fact]
    public void ARecentSuccessWithoutWarningsIsOk()
    {
        var status = OperationsStatusRules.Evaluate("backup", File("succeeded", Now.AddHours(-6)), false, Day, Now);

        Assert.Equal(OperationsStates.Ok, status.State);
        Assert.Null(status.Code);
        Assert.Equal(Now.AddHours(-1), status.LastRunAtUtc);
        Assert.Equal(Now.AddHours(-6), status.LastSuccessAtUtc);
    }

    [Fact]
    public void ARecentSuccessWithWarningsIsAWarning()
    {
        var status = OperationsStatusRules.Evaluate("maintenance", File("succeeded", Now.AddHours(-1), null, "disk_space_low"), false, Day, Now);

        Assert.Equal(OperationsStates.Warning, status.State);
        Assert.Equal(["disk_space_low"], status.Warnings);
    }

    [Fact]
    public void AFailedRunIsReportedWithItsCodeAndTheLastSuccessIsKept()
    {
        var status = OperationsStatusRules.Evaluate("backup", File("failed", Now.AddHours(-30), "database_dump_failed"), false, Day, Now);

        Assert.Equal(OperationsStates.Failed, status.State);
        Assert.Equal("database_dump_failed", status.Code);
        Assert.Equal(Now.AddHours(-30), status.LastSuccessAtUtc);
    }

    [Fact]
    public void ASuccessOlderThanTheIntervalIsOverdue()
    {
        Assert.Equal(OperationsStates.Overdue, OperationsStatusRules.Evaluate("backup", File("succeeded", Now.AddHours(-27)), false, Day, Now).State);
        Assert.Equal(OperationsStates.Ok, OperationsStatusRules.Evaluate("backup", File("succeeded", Now - Day), false, Day, Now).State);
        Assert.Equal(OperationsStates.Overdue, OperationsStatusRules.Evaluate("backup", File("succeeded", null), false, Day, Now).State);
    }

    [Fact]
    public void NoFileIsMissingAndAnInvalidFileIsUnreadable()
    {
        Assert.Equal(OperationsStates.Missing, OperationsStatusRules.Evaluate("repository", null, false, Day, Now).State);
        Assert.Equal(OperationsStates.Unreadable, OperationsStatusRules.Evaluate("repository", null, true, Day, Now).State);
    }

    [Theory]
    [InlineData(new[] { "ok", "ok", "ok" }, "ok")]
    [InlineData(new[] { "ok", "warning", "ok" }, "warning")]
    [InlineData(new[] { "warning", "failed", "ok" }, "error")]
    [InlineData(new[] { "ok", "ok", "overdue" }, "error")]
    [InlineData(new[] { "missing", "ok", "ok" }, "error")]
    [InlineData(new[] { "ok", "unreadable", "warning" }, "error")]
    public void TheOverallStateIsTheWorstTask(string[] states, string overall)
    {
        var tasks = states.Select((state, i) => new OperationsTaskStatus(OperationsTasks.All[i], state, null, [], null, null));

        Assert.Equal(overall, OperationsStatusRules.Overall(tasks));
    }
}
