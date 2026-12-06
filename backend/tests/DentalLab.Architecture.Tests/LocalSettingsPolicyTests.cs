using System.Xml.Linq;

namespace DentalLab.Architecture.Tests;

/// <summary>
/// D028 (2026-12-06): the developer-specific appsettings.Local.json and its template are never copied
/// to the build output or published, and the tracked template holds no real credential.
/// </summary>
public sealed class LocalSettingsPolicyTests
{
    private static string ApiDirectory => Path.Combine(BackendLayout.SourceRoot, "DentalLab.Api");

    [Theory]
    [InlineData("appsettings.Local.json")]
    [InlineData("appsettings.Local.example.json")]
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
    public void LocalSettingsAreNotCopiedToTheBuildOutput(string fileName)
    {
        var item = ContentUpdates().First(element => Includes(element, fileName));

        Assert.Equal("Never", (string?)item.Attribute("CopyToOutputDirectory"));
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
