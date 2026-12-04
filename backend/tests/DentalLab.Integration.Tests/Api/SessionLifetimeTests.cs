using System.Net;
using DentalLab.Api.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace DentalLab.Integration.Tests.Api;

/// <summary>
/// Session expiry (approved 2026-12-03): 60 minutes of inactivity, 12 hours absolute, with a
/// controllable clock. Identity's security-stamp check needs the database, so these database-free
/// tests push its interval out of reach; it is exercised by the PostgreSQL login tests.
/// </summary>
public sealed class SessionLifetimeTests : IDisposable
{
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 3, 8, 0, 0, TimeSpan.Zero));
    private readonly TestApiFactory _factory;

    public SessionLifetimeTests()
    {
        _factory = new TestApiFactory(configureServices: services =>
        {
            services.AddSingleton<TimeProvider>(_clock);
            services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromDays(3650));
        });
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task SessionEndsAfterTheIdleTimeout()
    {
        using var client = await SignedInClientAsync();

        _clock.Advance(AuthenticationConfiguration.IdleTimeout + TimeSpan.FromMinutes(1));

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client));
    }

    [Fact]
    public async Task ActivityKeepsTheSessionAliveBeyondTheIdleTimeout()
    {
        using var client = await SignedInClientAsync();

        for (var i = 0; i < 6; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(40));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client)); // 4 hours in total, never idle 60 min
        }
    }

    [Fact]
    public async Task SessionEndsAtTheAbsoluteLifetimeDespiteActivity()
    {
        using var client = await SignedInClientAsync();
        var elapsed = TimeSpan.Zero;

        while (elapsed + TimeSpan.FromMinutes(40) < AuthenticationConfiguration.AbsoluteLifetime)
        {
            _clock.Advance(TimeSpan.FromMinutes(40));
            elapsed += TimeSpan.FromMinutes(40);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client));
        }

        _clock.Advance(AuthenticationConfiguration.AbsoluteLifetime - elapsed);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client)); // the cookie was removed, too
    }

    private async Task<HttpClient> SignedInClientAsync()
    {
        var client = _factory.CreateHttpsClient();
        using var response = await client.PostAsync(new Uri("/api/test-auth/sign-in", UriKind.Relative), content: null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return client;
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/test-auth/protected", UriKind.Relative));
        return response.StatusCode;
    }
}
