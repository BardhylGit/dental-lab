using System.Net;

namespace DentalLab.Integration.Tests.Api;

/// <summary>
/// Deny by default (ADR 0003, T07): an action that declares no authorization is unreachable, and
/// unknown routes are still 404 ProblemDetails (no fallback policy that would turn them into 401).
/// </summary>
public sealed class DefaultDenyTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task UndeclaredEndpointIsUnauthorizedForAnonymousCallers()
    {
        using var client = _factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/api/test-undeclared", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task UndeclaredEndpointIsForbiddenForSignedInUsers()
    {
        using var client = _factory.CreateHttpsClient();
        using var signIn = await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);

        using var declared = await client.GetAsync(new Uri("/api/test-auth/protected", UriKind.Relative));
        using var undeclared = await client.GetAsync(new Uri("/api/test-undeclared", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, signIn.StatusCode);
        Assert.Equal(HttpStatusCode.OK, declared.StatusCode);
        await ProblemDetailsAssert.IsProblemAsync(undeclared, HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task UnknownRoutesAreStillNotFound()
    {
        using var client = _factory.CreateHttpsClient();

        using var response = await client.GetAsync(new Uri("/api/no-such-route", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.NotFound, "not_found");
    }
}
