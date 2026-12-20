using System.Xml.Linq;

namespace DentalLab.Architecture.Tests;

/// <summary>
/// The API site's IIS settings (T18, T32): no Server or X-Powered-By header, and a request-filtering limit
/// that lets the application itself answer an oversized attachment upload.
/// </summary>
public sealed class ApiWebConfigTests
{
    private static readonly XDocument WebConfig = XDocument.Load(Path.Combine(BackendLayout.SourceRoot, "DentalLab.Api", "web.config"));

    private static XElement SystemWebServer =>
        WebConfig.Descendants("system.webServer").Single();

    [Fact]
    public void RemovesTheServerAndPoweredByHeaders()
    {
        var requestFiltering = SystemWebServer.Element("security")?.Element("requestFiltering");
        Assert.Equal("true", (string?)requestFiltering?.Attribute("removeServerHeader"));

        var removed = SystemWebServer.Element("httpProtocol")?.Element("customHeaders")?.Elements("remove")
            .Select(element => (string?)element.Attribute("name"));
        Assert.Contains("X-Powered-By", removed ?? []);
    }

    [Fact]
    public void RequestLimitCoversTheDefaultAttachmentLimitPlusMultipartOverhead()
    {
        var limit = (long?)SystemWebServer.Element("security")?.Element("requestFiltering")?.Element("requestLimits")?.Attribute("maxAllowedContentLength");

        Assert.NotNull(limit);
        Assert.True(limit >= (100L * 1024 * 1024) + (1024 * 1024));
    }
}
