using System.Net;
using DentalLab.Api.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace DentalLab.Integration.Tests.Api;

/// <summary>CORS for the separate frontend origin (ADR 0003): allow-list, credentials, preflight, config rules.</summary>
public sealed class CorsTests : IDisposable
{
    private const string UntrustedOrigin = "https://evil.example";

    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task TrustedOriginGetsCorsHeadersWithCredentials()
    {
        using var response = await SendAsync(HttpMethod.Get, "/health", TestApiFactory.TrustedOrigin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TestApiFactory.TrustedOrigin, Header(response, "Access-Control-Allow-Origin"));
        Assert.Equal("true", Header(response, "Access-Control-Allow-Credentials"));
        Assert.Contains("X-Correlation-ID", Header(response, "Access-Control-Expose-Headers"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UntrustedOriginGetsNoCorsHeaders()
    {
        using var response = await SendAsync(HttpMethod.Get, "/health", UntrustedOrigin);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task PreflightFromTrustedOriginAllowsMethodAndHeaders()
    {
        using var response = await SendAsync(HttpMethod.Options, "/api/test-probe/commands", TestApiFactory.TrustedOrigin, request =>
        {
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "content-type,x-xsrf-token,idempotency-key");
        });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(TestApiFactory.TrustedOrigin, Header(response, "Access-Control-Allow-Origin"));
        Assert.Equal("true", Header(response, "Access-Control-Allow-Credentials"));
        Assert.Contains("POST", Header(response, "Access-Control-Allow-Methods"), StringComparison.Ordinal);
        var allowedHeaders = Header(response, "Access-Control-Allow-Headers");
        Assert.Contains("x-xsrf-token", allowedHeaders, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("idempotency-key", allowedHeaders, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(response.Headers.GetValues("Access-Control-Max-Age").SingleOrDefault());
    }

    [Fact]
    public async Task PreflightFromUntrustedOriginIsRejected()
    {
        using var response = await SendAsync(HttpMethod.Options, "/api/test-probe/commands", UntrustedOrigin, request =>
            request.Headers.Add("Access-Control-Request-Method", "POST"));

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task PreflightNeverAllowsUnlistedHeaders()
    {
        // ASP.NET Core answers with the policy's header list; the browser then blocks the request
        // because the requested header isn't in it.
        using var response = await SendAsync(HttpMethod.Options, "/api/test-probe/commands", TestApiFactory.TrustedOrigin, request =>
        {
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "x-not-allowed");
        });

        var allowedHeaders = response.Headers.TryGetValues("Access-Control-Allow-Headers", out var values) ? string.Join(",", values) : string.Empty;
        Assert.DoesNotContain("x-not-allowed", allowedHeaders, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConfiguredOriginMatchesRegardlessOfCaseDefaultPortAndTrailingSlash()
    {
        await using var factory = new TestApiFactory(settings: new Dictionary<string, string?>
        {
            [CorsConfiguration.AllowedOriginsKey + ":0"] = "HTTPS://DentalLab.Test:443/",
        });
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("Origin", "https://dentallab.test");

        using var response = await client.SendAsync(request);

        Assert.Equal("https://dentallab.test", Header(response, "Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("http://dentallab.test")]
    [InlineData("https://dentallab.test:8443")]
    [InlineData("https://sub.dentallab.test")]
    [InlineData("https://dentallab.test.evil.example")]
    [InlineData("null")]
    public async Task NearMissOriginsAreNotAllowed(string origin)
    {
        using var response = await SendAsync(HttpMethod.Get, "/health", origin);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("Testing", "*")]
    [InlineData("Production", "*")]
    [InlineData("Testing", "https://*.dentallab.test")]
    public void WildcardOriginIsRejectedInEveryEnvironment(string environment, string origin)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Validate(environment, origin));

        Assert.Contains("wildcard", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ProductionRequiresAtLeastOneOrigin()
    {
        Assert.Throws<InvalidOperationException>(() => Validate(Environments.Production));
    }

    [Fact]
    public void ProductionRequiresHttpsOrigins()
    {
        Assert.Throws<InvalidOperationException>(() => Validate(Environments.Production, "http://dentallab.lan"));
    }

    [Theory]
    [InlineData("dentallab.lan")]
    [InlineData("https://dentallab.lan/app")]
    [InlineData("ftp://dentallab.lan")]
    public void MalformedOriginsAreRejected(string origin)
    {
        Assert.Throws<InvalidOperationException>(() => Validate("Testing", origin));
    }

    [Fact]
    public void OriginsAreNormalized()
    {
        var origins = Validate(Environments.Production, "HTTPS://DentalLab.lan/", "https://dentallab.lan", " https://dentallab.lan:8443 ");

        Assert.Equal(["https://dentallab.lan", "https://dentallab.lan:8443"], origins);
    }

    [Fact]
    public void EmptyOriginsAreAllowedOutsideProduction()
    {
        Assert.Empty(Validate("Testing"));
    }

    [Fact]
    public async Task StartupFailsInProductionWithoutOrigins()
    {
        await using var production = new TestApiFactory(environment: Environments.Production, settings: new Dictionary<string, string?>());

        var exception = Record.Exception(() => production.Services);

        Assert.NotNull(exception);
    }

    private static IReadOnlyList<string> Validate(string environment, params string[] origins)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(origins.Select((origin, index) =>
                new KeyValuePair<string, string?>($"{CorsConfiguration.AllowedOriginsKey}:{index}", origin)))
            .Build();
        return CorsConfiguration.GetValidatedOrigins(configuration, new Environment(environment));
    }

    private static string Header(HttpResponseMessage response, string name) =>
        string.Join(",", response.Headers.GetValues(name));

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string origin, Action<HttpRequestMessage>? configure = null)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Origin", origin);
        configure?.Invoke(request);
        return await client.SendAsync(request);
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "DentalLab.Api";

        public string ContentRootPath { get; set; } = Path.GetTempPath();

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
