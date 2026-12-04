using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DentalLab.Api.Identity;

namespace DentalLab.Integration.Tests.Api;

/// <summary>A clock the tests move forward explicitly (session expiry).</summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan duration) => _now += duration;
}

/// <summary>Helpers that mirror what the SPA's API client does.</summary>
internal static class AuthTestSupport
{
    /// <summary>GET /api/antiforgery/token, like the SPA before its first mutation.</summary>
    public static async Task<string> GetAntiforgeryTokenAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/antiforgery/token", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = body.RootElement.GetProperty("token").GetString();
        Assert.False(string.IsNullOrEmpty(token));
        return token!;
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string? token, object? body = null) =>
        SendAsync(client, HttpMethod.Post, path, token, body);

    /// <summary>The Set-Cookie header for one cookie, or null.</summary>
    public static string? SetCookie(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(value => value.StartsWith(name + "=", StringComparison.Ordinal))
            : null;

    /// <summary>"name=value" from a Set-Cookie header, for sending it manually.</summary>
    public static string CookiePair(string setCookie) => setCookie.Split(';')[0];
}
