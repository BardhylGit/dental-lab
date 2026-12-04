using System.Net;
using DentalLab.Api.Identity;

namespace DentalLab.Integration.Tests.Api;

/// <summary>Antiforgery contract with the SPA (ADR 0003): token endpoint, X-XSRF-TOKEN, rejections.</summary>
public sealed class AntiforgeryTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task TokenEndpointReturnsATokenAndASecureHostOnlyCookie()
    {
        using var client = _factory.CreateHttpsClient(handleCookies: false);

        using var response = await client.GetAsync(new Uri("/api/antiforgery/token", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("\"token\":\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);

        var cookie = AuthTestSupport.SetCookie(response, AntiforgeryConfiguration.CookieName)?.ToUpperInvariant();
        Assert.NotNull(cookie);
        Assert.Contains("; SECURE", cookie, StringComparison.Ordinal);
        Assert.Contains("; HTTPONLY", cookie, StringComparison.Ordinal);
        Assert.Contains("; SAMESITE=STRICT", cookie, StringComparison.Ordinal);
        Assert.Contains("; PATH=/", cookie, StringComparison.Ordinal);
        Assert.DoesNotContain("DOMAIN=", cookie, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnonymousMutationWithAValidTokenSucceeds()
    {
        using var client = _factory.CreateHttpsClient();
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);

        using var response = await AuthTestSupport.PostAsync(client, "/api/test-auth/anonymous-mutation", token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task MutationWithoutTheHeaderIsRejected()
    {
        using var client = _factory.CreateHttpsClient();
        await AuthTestSupport.GetAntiforgeryTokenAsync(client); // cookie present, header missing

        using var response = await AuthTestSupport.PostAsync(client, "/api/test-auth/anonymous-mutation", token: null);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "antiforgery_validation_failed");
    }

    [Fact]
    public async Task MutationWithoutTheCookieIsRejected()
    {
        using var tokenClient = _factory.CreateHttpsClient();
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(tokenClient);
        using var noCookies = _factory.CreateHttpsClient(handleCookies: false);

        using var response = await AuthTestSupport.PostAsync(noCookies, "/api/test-auth/anonymous-mutation", token);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "antiforgery_validation_failed");
    }

    [Fact]
    public async Task MutationWithAnInvalidTokenIsRejected()
    {
        using var client = _factory.CreateHttpsClient();
        await AuthTestSupport.GetAntiforgeryTokenAsync(client);

        using var response = await AuthTestSupport.PostAsync(client, "/api/test-auth/anonymous-mutation", "not-a-real-token");

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "antiforgery_validation_failed");
    }

    [Fact]
    public async Task ATokenFromAnotherBrowserSessionIsRejected()
    {
        using var attacker = _factory.CreateHttpsClient();
        var foreignToken = await AuthTestSupport.GetAntiforgeryTokenAsync(attacker);
        using var victim = _factory.CreateHttpsClient();
        await AuthTestSupport.GetAntiforgeryTokenAsync(victim); // victim's own cookie

        using var response = await AuthTestSupport.PostAsync(victim, "/api/test-auth/anonymous-mutation", foreignToken);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "antiforgery_validation_failed");
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task EveryStateChangingMethodIsProtected(string method)
    {
        using var client = _factory.CreateHttpsClient();
        await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);

        using var withoutToken = await AuthTestSupport.SendAsync(client, new HttpMethod(method), "/api/test-auth/mutation", token: null);
        using var withToken = await AuthTestSupport.SendAsync(client, new HttpMethod(method), "/api/test-auth/mutation", token);

        await ProblemDetailsAssert.IsProblemAsync(withoutToken, HttpStatusCode.BadRequest, "antiforgery_validation_failed");
        Assert.Equal(HttpStatusCode.NoContent, withToken.StatusCode);
    }

    [Fact]
    public async Task SafeMethodsNeedNoToken()
    {
        using var client = _factory.CreateHttpsClient();
        await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);

        using var response = await client.GetAsync(new Uri("/api/test-auth/protected", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TokenIsBoundToTheUserSoItMustBeRefreshedAfterSignIn()
    {
        using var client = _factory.CreateHttpsClient();
        var anonymousToken = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);

        using var withOldToken = await AuthTestSupport.PostAsync(client, "/api/test-auth/mutation", anonymousToken);
        var freshToken = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        using var withFreshToken = await AuthTestSupport.PostAsync(client, "/api/test-auth/mutation", freshToken);

        await ProblemDetailsAssert.IsProblemAsync(withOldToken, HttpStatusCode.BadRequest, "antiforgery_validation_failed");
        Assert.Equal(HttpStatusCode.NoContent, withFreshToken.StatusCode);
    }

    [Fact]
    public async Task LoginRequiresTheTokenBeforeAnythingElse()
    {
        using var client = _factory.CreateHttpsClient();

        using var response = await AuthTestSupport.PostAsync(client, "/api/auth/login", token: null, new { userName = "x", password = "y" });

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "antiforgery_validation_failed");
    }

    [Fact]
    public async Task LoginValidatesItsInputBeforeTouchingTheDatabase()
    {
        using var client = _factory.CreateHttpsClient();
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);

        using var response = await AuthTestSupport.PostAsync(client, "/api/auth/login", token, new { userName = "", password = "" });

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("userName", out _));
        Assert.True(problem.GetProperty("errors").TryGetProperty("password", out _));
    }

    [Fact]
    public async Task CorsPreflightAllowsTheLoginRequestFromTheTrustedOrigin()
    {
        using var client = _factory.CreateHttpsClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/auth/login");
        request.Headers.Add("Origin", TestApiFactory.TrustedOrigin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type,x-xsrf-token");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(TestApiFactory.TrustedOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", response.Headers.GetValues("Access-Control-Allow-Credentials").Single());
        Assert.Contains("X-XSRF-TOKEN", string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers")), StringComparison.OrdinalIgnoreCase);
    }
}
