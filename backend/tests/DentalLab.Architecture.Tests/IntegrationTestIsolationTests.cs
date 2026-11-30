using System.Xml.Linq;

namespace DentalLab.Architecture.Tests;

/// <summary>
/// D032: PostgreSQL integration tests use only Testcontainers. The integration test project must
/// not read connection details from configuration, user-secrets, environment variables or local
/// settings files, so it can never connect to a developer's PostgreSQL installation.
/// </summary>
public sealed class IntegrationTestIsolationTests
{
    private const string IntegrationTestProject = "DentalLab.Integration.Tests";

    private static readonly string[] ForbiddenConfigurationCalls =
        ["AddUserSecrets", "AddEnvironmentVariables", "GetEnvironmentVariable", "AddJsonFile("];

    private static string ProjectDirectory => Path.Combine(BackendLayout.BackendRoot, "tests", IntegrationTestProject);

    [Fact]
    public void IntegrationTestProjectHasNoUserSecretsOrLocalSettings()
    {
        var project = XDocument.Load(Path.Combine(ProjectDirectory, IntegrationTestProject + ".csproj"));

        Assert.Empty(project.Descendants("UserSecretsId"));
        Assert.Empty(Directory.EnumerateFiles(ProjectDirectory, "appsettings*.json", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public void IntegrationTestsDoNotReadDatabaseSettingsFromTheEnvironment()
    {
        var offending = Directory
            .EnumerateFiles(ProjectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => ForbiddenConfigurationCalls
                .Where(call => File.ReadAllText(path).Contains(call, StringComparison.Ordinal))
                .Select(call => $"{Path.GetFileName(path)}: {call}"))
            .ToList();

        Assert.True(offending.Count == 0, $"Integration tests must take PostgreSQL only from Testcontainers: {string.Join("; ", offending)}.");
    }
}
