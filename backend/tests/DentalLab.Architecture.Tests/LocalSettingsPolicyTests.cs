using System.Xml.Linq;

namespace DentalLab.Architecture.Tests;

/// <summary>
/// D028 (2026-12-06): the developer-specific appsettings.Local.json and its template are never copied
/// to the build output or published, and the tracked template holds no real credential.
/// </summary>
public sealed class LocalSettingsPolicyTests
{
    private static string ApiDirectory => Path.Combine(BackendLayout.SourceRoot, "DentalLab.Api");

    /// <summary>The only settings files that ship: the base file and the non-secret production file.</summary>
    private static readonly string[] RuntimeSettings = ["appsettings.json", "appsettings.Production.json"];

    [Theory]
    [InlineData("appsettings.Local.json")]
    [InlineData("appsettings.Local.example.json")]
    [InlineData("appsettings-example.Local.json")]
    [InlineData("appsettings-example.Local.example.json")]
    [InlineData("appsettings.Development.json")]
    public void LocalAndDevelopmentSettingsAreNeverPublished(string fileName)
    {
        var item = ContentUpdates().FirstOrDefault(element => Includes(element, fileName));

        Assert.True(item is not null, $"{fileName} needs a <Content Update> entry in DentalLab.Api.csproj.");
        Assert.Equal("Never", (string?)item.Attribute("CopyToPublishDirectory"));
    }

    [Theory]
    [InlineData("appsettings.Local.json")]
    [InlineData("appsettings.Local.example.json")]
    [InlineData("appsettings-example.Local.json")]
    [InlineData("appsettings-example.Local.example.json")]
    public void LocalSettingsAreNotCopiedToTheBuildOutput(string fileName)
    {
        var item = ContentUpdates().FirstOrDefault(element => Includes(element, fileName));

        Assert.True(item is not null, $"{fileName} needs a <Content Update> entry in DentalLab.Api.csproj.");
        Assert.Equal("Never", (string?)item.Attribute("CopyToOutputDirectory"));
    }

    /// <summary>
    /// Any other settings file in the Api folder (a new local copy or template, whatever its name) must be
    /// excluded explicitly: never published, and never copied to the build output unless it is the
    /// Development file.
    /// </summary>
    [Fact]
    public void EverySettingsFileBesidesTheRuntimeOnesIsExcluded()
    {
        var others = Directory.EnumerateFiles(ApiDirectory, "appsettings*.json", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => !RuntimeSettings.Contains(name, StringComparer.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(others);
        foreach (var name in others)
        {
            var item = ContentUpdates().FirstOrDefault(element => Includes(element, name!));
            Assert.True(item is not null, $"{name} needs a <Content Update> entry in DentalLab.Api.csproj.");
            Assert.Equal("Never", (string?)item.Attribute("CopyToPublishDirectory"));
            if (!string.Equals(name, "appsettings.Development.json", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Equal("Never", (string?)item.Attribute("CopyToOutputDirectory"));
            }
        }
    }

    /// <summary>
    /// This project references the Api, so the Api's copied content lands in this test's own output: no
    /// local or example settings file may be there (verify after a clean build; stale files fail the test).
    /// </summary>
    [Fact]
    public void TheBuildOutputHoldsNoLocalOrExampleSettings()
    {
        var copied = Directory.EnumerateFiles(AppContext.BaseDirectory, "appsettings*.json", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => name!.Contains("local", StringComparison.OrdinalIgnoreCase) || name.Contains("example", StringComparison.OrdinalIgnoreCase));

        Assert.Empty(copied);
    }

    [Fact]
    public void TemplateContainsOnlyAPlaceholderPassword()
    {
        var template = File.ReadAllText(Path.Combine(ApiDirectory, "appsettings.Local.example.json"));

        Assert.Contains("\"DentalLab\"", template, StringComparison.Ordinal);
        Assert.Contains("Password=YOUR_PASSWORD", template, StringComparison.Ordinal);
        Assert.Contains("Username=dentallab", template, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Api is the EF Core design-time startup project, so it references the Design package; the
    /// package (and Roslyn) must stay out of the production publish output.
    /// </summary>
    [Fact]
    public void DesignTimePackageIsNeverPublished()
    {
        var reference = XDocument.Load(Path.Combine(ApiDirectory, "DentalLab.Api.csproj"))
            .Descendants("PackageReference")
            .Single(element => (string?)element.Attribute("Include") == "Microsoft.EntityFrameworkCore.Design");

        Assert.Equal("false", (string?)reference.Attribute("Publish"));
        Assert.Equal("all", (string?)reference.Attribute("PrivateAssets"));
    }

    /// <summary>The design-time factory lives in the Api, so no other source project needs the Design package.</summary>
    [Theory]
    [InlineData("DentalLab.Domain")]
    [InlineData("DentalLab.Application")]
    [InlineData("DentalLab.Infrastructure")]
    public void OnlyTheApiReferencesTheDesignPackage(string project)
    {
        var references = XDocument.Load(Path.Combine(BackendLayout.SourceRoot, project, project + ".csproj"))
            .Descendants("PackageReference")
            .Select(element => (string?)element.Attribute("Include"));

        Assert.DoesNotContain("Microsoft.EntityFrameworkCore.Design", references);
    }

    private static IEnumerable<XElement> ContentUpdates() =>
        XDocument.Load(Path.Combine(ApiDirectory, "DentalLab.Api.csproj"))
            .Descendants("Content")
            .Where(element => element.Attribute("Update") is not null);

    private static bool Includes(XElement element, string fileName) =>
        ((string?)element.Attribute("Update") ?? string.Empty)
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(fileName, StringComparer.OrdinalIgnoreCase);
}
