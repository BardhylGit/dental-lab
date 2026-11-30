namespace DentalLab.Architecture.Tests;

/// <summary>
/// The backend is an independent REST API (ADR 0001, ADR 0002): it serves no frontend files,
/// has no SPA fallback and needs no Node.js tooling to build, test or publish.
/// </summary>
public sealed class FrontendIndependenceTests
{
    private const string ApiProject = "DentalLab.Api";

    private static readonly string[] SpaPropertyNames = ["SpaRoot", "SpaProxyServerUrl", "SpaProxyLaunchCommand"];

    private static readonly string[] SpaHostingCalls = ["UseStaticFiles", "MapStaticAssets", "MapFallbackToFile", "UseSpa", "UseSpaStaticFiles"];

    [Fact]
    public void ApiProjectHasNoSpaIntegration()
    {
        var project = BackendLayout.ReadProject(ApiProject);

        Assert.DoesNotContain(project.PropertyNames, name => SpaPropertyNames.Contains(name, StringComparer.OrdinalIgnoreCase));
        Assert.DoesNotContain(project.PackageReferences, package => package.Contains("Spa", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ApiProjectHasNoWebRootFolder()
    {
        Assert.False(Directory.Exists(Path.Combine(BackendLayout.SourceRoot, ApiProject, "wwwroot")));
    }

    [Fact]
    public void BackendSourceDoesNotHostStaticFilesOrSpaFallback()
    {
        var offending = SourceFiles()
            .SelectMany(file => SpaHostingCalls
                .Where(call => File.ReadAllText(file).Contains(call + "(", StringComparison.Ordinal))
                .Select(call => $"{Path.GetRelativePath(BackendLayout.BackendRoot, file)}: {call}"))
            .ToList();

        Assert.True(offending.Count == 0, $"Frontend hosting found: {string.Join("; ", offending)}.");
    }

    [Fact]
    public void BackendHasNoNodeTooling()
    {
        var nodeFiles = Directory
            .EnumerateFiles(BackendLayout.BackendRoot, "package.json", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .ToList();

        Assert.Empty(nodeFiles);
    }

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(BackendLayout.SourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path));

    private static bool IsBuildOutput(string path)
    {
        var separator = Path.DirectorySeparatorChar;
        return path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase);
    }
}
