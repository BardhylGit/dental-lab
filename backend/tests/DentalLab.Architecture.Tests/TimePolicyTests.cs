namespace DentalLab.Architecture.Tests;

/// <summary>
/// Timestamps are UTC and business dates are Europe/Tirane (BusinessCalendar + injected TimeProvider).
/// Application code never depends on the server's local time zone.
/// </summary>
public sealed class TimePolicyTests
{
    private static readonly string[] LocalTimeApis =
        ["DateTime.Now", "DateTime.Today", "DateTimeOffset.Now", "TimeZoneInfo.Local", ".ToLocalTime("];

    [Fact]
    public void ApplicationCodeNeverUsesTheServersLocalTime()
    {
        var offending = Directory
            .EnumerateFiles(BackendLayout.SourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => LocalTimeApis
                .Where(api => File.ReadAllText(path).Contains(api, StringComparison.Ordinal))
                .Select(api => $"{Path.GetRelativePath(BackendLayout.BackendRoot, path)}: {api}"))
            .ToList();

        Assert.True(offending.Count == 0, $"Local-time APIs found: {string.Join("; ", offending)}.");
    }
}
