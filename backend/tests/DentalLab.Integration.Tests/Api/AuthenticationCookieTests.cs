using System.Net;
using DentalLab.Api.Identity;

namespace DentalLab.Integration.Tests.Api;

/// <summary>The authentication cookie's attributes and REST 401/403 behavior (ADR 0003, T06).</summary>
public sealed class AuthenticationCookieTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task SignInSetsAHostOnlySecureHttpOnlyStrictBrowserSessionCookie()
    {
        using var client = _factory.CreateHttpsClient(handleCookies: false);

        using var response = await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);

        var cookie = AuthTestSupport.SetCookie(response, AuthenticationConfiguration.CookieName);
        Assert.NotNull(cookie);
        var attributes = cookie!.ToUpperInvariant();
        Assert.StartsWith("__HOST-", attributes, StringComparison.Ordinal); // browser-enforced: Secure, Path=/, no Domain
        Assert.Contains("; SECURE", attributes, StringComparison.Ordinal);
        Assert.Contains("; HTTPONLY", attributes, StringComparison.Ordinal);
        Assert.Contains("; SAMESITE=STRICT", attributes, StringComparison.Ordinal);
        Assert.Contains("; PATH=/", attributes, StringComparison.Ordinal);
        Assert.DoesNotContain("DOMAIN=", attributes, StringComparison.Ordinal);   // host-only
        Assert.DoesNotContain("EXPIRES=", attributes, StringComparison.Ordinal);  // browser-session cookie
        Assert.DoesNotContain("MAX-AGE=", attributes, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/test-auth/protected")]
    [InlineData("/api/auth/me")]
    public async Task UnauthenticatedRequestReturns401ProblemWithoutRedirect(string path)
    {
        using var client = _factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task UnauthenticatedMutationReturns401BeforeAntiforgery()
    {
        using var client = _factory.CreateHttpsClient();

        using var response = await AuthTestSupport.PostAsync(client, "/api/test-auth/mutation", token: null);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task AuthenticatedRequestSucceeds()
    {
        using var client = _factory.CreateHttpsClient();
        await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);

        using var response = await client.GetAsync(new Uri("/api/test-auth/protected", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TestAuthController.UserName, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ForbiddenRequestReturns403ProblemWithoutRedirect()
    {
        using var client = _factory.CreateHttpsClient();
        await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);

        using var response = await client.GetAsync(new Uri("/api/test-auth/forbidden", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task A401CarriesCorsHeadersSoTheSpaCanReadIt()
    {
        using var client = _factory.CreateHttpsClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Add("Origin", TestApiFactory.TrustedOrigin);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(TestApiFactory.TrustedOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", response.Headers.GetValues("Access-Control-Allow-Credentials").Single());
        Assert.Contains("X-Correlation-ID", response.Headers.GetValues("Access-Control-Expose-Headers").Single(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LogoutEndsTheSessionAndExpiresTheCookie()
    {
        using var client = _factory.CreateHttpsClient();
        await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);

        using var logout = await AuthTestSupport.PostAsync(client, "/api/auth/logout", token);
        using var after = await client.GetAsync(new Uri("/api/test-auth/protected", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Contains("expires=Thu, 01 Jan 1970", AuthTestSupport.SetCookie(logout, AuthenticationConfiguration.CookieName), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task LogoutRequiresTheAntiforgeryToken()
    {
        using var client = _factory.CreateHttpsClient();
        await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);

        using var logout = await AuthTestSupport.PostAsync(client, "/api/auth/logout", token: null);
        using var after = await client.GetAsync(new Uri("/api/test-auth/protected", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(logout, HttpStatusCode.BadRequest, "antiforgery_validation_failed");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }
}
