using System.Net;
using DentalLab.Api.Configuration;
using DentalLab.Api.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DentalLab.Integration.Tests.Api;

/// <summary>
/// Data Protection (D028): keys under {DataRoot}/keys, application name DentalLab, so cookies and
/// antiforgery tokens survive a restart (a new host on the same key ring) but not a foreign key ring.
/// </summary>
public sealed class DataProtectionTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "dentallab-dp-" + Guid.NewGuid().ToString("N"));
    private readonly string _otherDataRoot = Path.Combine(Path.GetTempPath(), "dentallab-dp-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task KeysArePersistedUnderTheDataRootWithTheFixedApplicationName()
    {
        await using var factory = new TestApiFactory(dataRoot: _dataRoot);
        using var client = factory.CreateHttpsClient();
        await AuthTestSupport.GetAntiforgeryTokenAsync(client);

        var keys = Directory.GetFiles(Path.Combine(_dataRoot, DataProtectionConfiguration.KeysDirectoryName), "key-*.xml");
        Assert.NotEmpty(keys);
        Assert.Equal(
            DataProtectionConfiguration.ApplicationName,
            factory.Services.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator);
    }

    [Fact]
    public async Task SessionAndAntiforgeryTokenSurviveARestartOnTheSameKeyRing()
    {
        string authCookie;
        string antiforgeryCookie;
        string token;
        await using (var first = new TestApiFactory(dataRoot: _dataRoot))
        {
            using var client = first.CreateHttpsClient(handleCookies: false);
            using var signIn = await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);
            authCookie = AuthTestSupport.CookiePair(AuthTestSupport.SetCookie(signIn, AuthenticationConfiguration.CookieName)!);

            using var tokenRequest = new HttpRequestMessage(HttpMethod.Get, "/api/antiforgery/token");
            tokenRequest.Headers.Add("Cookie", authCookie);
            using var tokenResponse = await client.SendAsync(tokenRequest);
            antiforgeryCookie = AuthTestSupport.CookiePair(AuthTestSupport.SetCookie(tokenResponse, AntiforgeryConfiguration.CookieName)!);
            token = System.Text.Json.JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString()!;
        }

        await using var restarted = new TestApiFactory(dataRoot: _dataRoot);
        using var after = restarted.CreateHttpsClient(handleCookies: false);
        using var protectedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/test-auth/protected");
        protectedRequest.Headers.Add("Cookie", authCookie);
        using var mutation = new HttpRequestMessage(HttpMethod.Post, "/api/test-auth/mutation");
        mutation.Headers.Add("Cookie", $"{authCookie}; {antiforgeryCookie}");
        mutation.Headers.Add(AntiforgeryConfiguration.HeaderName, token);

        using var protectedResponse = await after.SendAsync(protectedRequest);
        using var mutationResponse = await after.SendAsync(mutation);

        Assert.Equal(HttpStatusCode.OK, protectedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, mutationResponse.StatusCode);
    }

    [Fact]
    public async Task ACookieFromAnotherKeyRingIsRejected()
    {
        string authCookie;
        await using (var first = new TestApiFactory(dataRoot: _dataRoot))
        {
            using var client = first.CreateHttpsClient(handleCookies: false);
            using var signIn = await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);
            authCookie = AuthTestSupport.CookiePair(AuthTestSupport.SetCookie(signIn, AuthenticationConfiguration.CookieName)!);
        }

        await using var other = new TestApiFactory(dataRoot: _otherDataRoot);
        using var otherClient = other.CreateHttpsClient(handleCookies: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/test-auth/protected");
        request.Headers.Add("Cookie", authCookie);

        using var response = await otherClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    public void Dispose()
    {
        foreach (var directory in new[] { _dataRoot, _otherDataRoot })
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
