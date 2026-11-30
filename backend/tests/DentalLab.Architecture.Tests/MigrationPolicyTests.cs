namespace DentalLab.Architecture.Tests;

/// <summary>
/// D030: the database schema changes only through the explicit migration step, never when the
/// application starts. No application code may migrate or create the database.
/// </summary>
public sealed class MigrationPolicyTests
{
    private static readonly string[] ForbiddenCalls = ["Migrate(", "MigrateAsync(", "EnsureCreated(", "EnsureCreatedAsync(", "EnsureDeleted("];

    [Fact]
    public void ApplicationCodeNeverMigratesOrCreatesTheDatabase()
    {
        var offending = Directory
            .EnumerateFiles(BackendLayout.SourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .SelectMany(path => ForbiddenCalls
                .Where(call => File.ReadAllText(path).Contains(call, StringComparison.Ordinal))
                .Select(call => $"{Path.GetRelativePath(BackendLayout.BackendRoot, path)}: {call}"))
            .ToList();

        Assert.True(offending.Count == 0, $"Database migration/creation found in application code: {string.Join("; ", offending)}.");
    }

    private static bool IsBuildOutput(string path)
    {
        var separator = Path.DirectorySeparatorChar;
        return path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase);
    }
}
