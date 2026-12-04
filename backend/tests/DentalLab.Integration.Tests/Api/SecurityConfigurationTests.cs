using DentalLab.Api.Configuration;
using DentalLab.Api.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DentalLab.Integration.Tests.Api;

/// <summary>The security configuration as resolved by the host in Production (inspected, not simulated).</summary>
public sealed class SecurityConfigurationTests : IDisposable
{
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "dentallab-prod-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ProductionUsesTheApprovedCookieAntiforgeryAndIdentitySettings()
    {
        await using var factory = new TestApiFactory(
            dataRoot: _dataRoot,
            environment: Environments.Production,
            settings: new Dictionary<string, string?> { [CorsConfiguration.AllowedOriginsKey + ":0"] = TestApiFactory.TrustedOrigin });

        var cookie = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        Assert.Equal("__Host-DentalLab.Auth", cookie.Cookie.Name);
        Assert.True(cookie.Cookie.HttpOnly);
        Assert.Equal(CookieSecurePolicy.Always, cookie.Cookie.SecurePolicy);
        Assert.Equal(SameSiteMode.Strict, cookie.Cookie.SameSite);
        Assert.Equal("/", cookie.Cookie.Path);
        Assert.Null(cookie.Cookie.Domain);
        Assert.Equal(TimeSpan.FromMinutes(60), cookie.ExpireTimeSpan);
        Assert.True(cookie.SlidingExpiration);
        Assert.Equal(TimeSpan.FromHours(12), AuthenticationConfiguration.AbsoluteLifetime);

        var antiforgery = factory.Services.GetRequiredService<IOptions<AntiforgeryOptions>>().Value;
        Assert.Equal("X-XSRF-TOKEN", antiforgery.HeaderName);
        Assert.Equal("__Host-DentalLab.Antiforgery", antiforgery.Cookie.Name);
        Assert.True(antiforgery.Cookie.HttpOnly);
        Assert.Equal(CookieSecurePolicy.Always, antiforgery.Cookie.SecurePolicy);
        Assert.Equal(SameSiteMode.Strict, antiforgery.Cookie.SameSite);

        var identity = factory.Services.GetRequiredService<IOptions<IdentityOptions>>().Value;
        Assert.Equal(6, identity.Password.RequiredLength);
        Assert.False(identity.Password.RequireDigit || identity.Password.RequireLowercase || identity.Password.RequireUppercase || identity.Password.RequireNonAlphanumeric);
        Assert.True(identity.Lockout.AllowedForNewUsers);
        Assert.Equal(5, identity.Lockout.MaxFailedAccessAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), identity.Lockout.DefaultLockoutTimeSpan);

        Assert.Equal(Path.Combine(_dataRoot, "keys"), DataProtectionConfiguration.GetKeysDirectory(factory.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), factory.Services.GetRequiredService<IHostEnvironment>()));
    }

    [Theory]
    [InlineData(new[] { "bootstrap-admin" }, true, 0)]
    [InlineData(new[] { "BOOTSTRAP-ADMIN", "--urls", "x" }, true, 2)]
    [InlineData(new[] { "--urls", "x" }, false, 2)]
    [InlineData(new string[0], false, 0)]
    public void BootstrapCommandIsRecognizedOnlyAsTheFirstArgument(string[] args, bool expected, int remaining)
    {
        Assert.Equal(expected, BootstrapAdminCommand.IsRequested(args, out var rest));
        Assert.Equal(remaining, rest.Length);
    }

    [Fact]
    public async Task BootstrapCommandRefusesToRunWithoutCredentialsAndNeverTouchesTheDatabase()
    {
        await using var factory = new TestApiFactory(); // unreachable database: any access would throw
        using var output = new StringWriter();

        var exitCode = await BootstrapAdminCommand.RunAsync(factory.Services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), output);

        Assert.Equal(2, exitCode);
        Assert.Contains("Bootstrap__AdminUserName", output.ToString(), StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dataRoot))
        {
            Directory.Delete(_dataRoot, recursive: true);
        }
    }
}
