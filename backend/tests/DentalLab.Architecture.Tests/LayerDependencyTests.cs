using System.Reflection;

namespace DentalLab.Architecture.Tests;

/// <summary>
/// Enforces the approved layer direction (ADR 0002, D021):
/// Api → Application/Infrastructure, Infrastructure → Application → Domain.
/// Domain and Application never depend on EF Core, ASP.NET Core or Npgsql.
/// </summary>
public sealed class LayerDependencyTests
{
    private static readonly Dictionary<string, string[]> AllowedProjectReferences = new(StringComparer.Ordinal)
    {
        ["DentalLab.Domain"] = [],
        ["DentalLab.Application"] = ["DentalLab.Domain"],
        ["DentalLab.Infrastructure"] = ["DentalLab.Application", "DentalLab.Domain"],
        ["DentalLab.Api"] = ["DentalLab.Application", "DentalLab.Infrastructure"],
    };

    private static readonly string[] TechnologyPrefixes = ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Microsoft.Extensions.Identity", "Npgsql"];

    private static readonly Dictionary<string, string[]> ForbiddenAssemblyPrefixes = new(StringComparer.Ordinal)
    {
        ["DentalLab.Domain"] = ["DentalLab.", .. TechnologyPrefixes],
        ["DentalLab.Application"] = ["DentalLab.Infrastructure", "DentalLab.Api", .. TechnologyPrefixes],
        ["DentalLab.Infrastructure"] = ["DentalLab.Api"],
    };

    public static TheoryData<string> SourceProjects => new(AllowedProjectReferences.Keys);

    public static TheoryData<string> CoreProjects => new("DentalLab.Domain", "DentalLab.Application");

    public static TheoryData<string> RestrictedAssemblies => new(ForbiddenAssemblyPrefixes.Keys);

    [Theory]
    [MemberData(nameof(SourceProjects))]
    public void ProjectReferencesFollowTheLayerDirection(string projectName)
    {
        var references = BackendLayout.ReadProject(projectName).ProjectReferences;

        var notAllowed = references.Except(AllowedProjectReferences[projectName], StringComparer.Ordinal).ToList();

        Assert.True(notAllowed.Count == 0, $"{projectName} must not reference: {string.Join(", ", notAllowed)}.");
    }

    [Theory]
    [MemberData(nameof(CoreProjects))]
    public void CoreProjectsDoNotDependOnEfCoreAspNetCoreOrNpgsql(string projectName)
    {
        var project = BackendLayout.ReadProject(projectName);

        Assert.Equal("Microsoft.NET.Sdk", project.Sdk);
        Assert.Empty(project.FrameworkReferences);
        Assert.DoesNotContain(project.PackageReferences, package => StartsWithAny(package, TechnologyPrefixes));
    }

    [Theory]
    [MemberData(nameof(RestrictedAssemblies))]
    public void CompiledAssembliesDoNotReferenceForbiddenAssemblies(string assemblyName)
    {
        var referenced = Assembly.Load(new AssemblyName(assemblyName))
            .GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty);

        var forbidden = referenced.Where(name => StartsWithAny(name, ForbiddenAssemblyPrefixes[assemblyName])).ToList();

        Assert.True(forbidden.Count == 0, $"{assemblyName} must not reference: {string.Join(", ", forbidden)}.");
    }

    private static bool StartsWithAny(string value, IEnumerable<string> prefixes) =>
        prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
