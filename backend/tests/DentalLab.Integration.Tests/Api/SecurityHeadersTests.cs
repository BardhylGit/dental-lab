using System.Net;
using DentalLab.Api.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DentalLab.Integration.Tests.Api;

/// <summary>
/// T32: every API response, including ProblemDetails from the exception handler, status-code pages and
/// unknown routes, carries the security headers; HSTS is sent on HTTPS only (and never in Development,
/// which isn't hosted here because it would load the developer's own secrets).
/// </summary>
public sealed class SecurityHeadersTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Theory]
    [InlineData("/health", HttpStatusCode.OK)]
    [InlineData("/api/test-probe/items", HttpStatusCode.OK)]
    [InlineData("/api/test-probe/throw", HttpStatusCode.InternalServerError)]
    [InlineData("/api/test-probe/status/409", HttpStatusCode.Conflict)]
    [InlineData("/api/no-such-route", HttpStatusCode.NotFound)]
    [InlineData("/api/auth/me", HttpStatusCode.Unauthorized)]
    public async Task EveryResponseCarriesTheSecurityHeaders(string path, HttpStatusCode expected)
    {
        using var client = _factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.Equal("DENY", Single(response, "X-Frame-Options"));
        Assert.Equal("no-referrer", Single(response, "Referrer-Policy"));
        Assert.Equal(SecurityHeadersMiddleware.ContentSecurityPolicy, Single(response, "Content-Security-Policy"));
        Assert.True(response.Headers.CacheControl?.NoStore, "Cache-Control: no-store expected.");
    }

    [Fact]
    public async Task HstsIsSentOnHttpsOutsideDevelopment()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://api.dentallab.test") });

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal("max-age=2592000", Single(response, "Strict-Transport-Security"));
    }

    [Fact]
    public async Task HstsIsNotSentOverPlainHttp()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://api.dentallab.test") });

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    private static string Single(HttpResponseMessage response, string name)
    {
        var values = response.Headers.TryGetValues(name, out var headerValues)
            ? headerValues.ToList()
            : response.Content.Headers.TryGetValues(name, out var contentValues) ? contentValues.ToList() : [];
        return Assert.Single(values);
    }
}
