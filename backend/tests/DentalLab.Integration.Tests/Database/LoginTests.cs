using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Infrastructure.Identity;
using DentalLab.Integration.Tests.Api;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Login, logout, me, password change and the bootstrap administrator against real PostgreSQL
/// (Testcontainers) and real Identity tables, migrated with the real migrations.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class LoginTests : IAsyncLifetime, IDisposable
{
    private const string Password = "correct-horse";

    private readonly PostgresServerFixture _server;
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "dentallab-login-" + Guid.NewGuid().ToString("N"));
    private TestDatabase? _database;
    private TestApiFactory? _factory;

    public LoginTests(PostgresServerFixture server)
    {
        _server = server;
    }

    private TestDatabase Database => _database ?? throw new InvalidOperationException("Not initialized.");

    private TestApiFactory Factory => _factory ?? throw new InvalidOperationException("Not initialized.");

    public async Task InitializeAsync()
    {
        _database = await _server.CreateDatabaseAsync();
        await _database.MigrateAsync();
        _factory = new TestApiFactory(_database.ConnectionString, _dataRoot);
    }

    public void Dispose() => _factory?.Dispose();

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        if (Directory.Exists(_dataRoot))
        {
            Directory.Delete(_dataRoot, recursive: true);
        }
    }

    [Fact]
    public async Task MigrationsCreateTheIdentityTablesWithAUniqueUserName()
    {
        await CreateUserAsync("ana");

        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
            """
            INSERT INTO identity.users ("Id", "UserName", "NormalizedUserName", "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
            VALUES (gen_random_uuid(), 'ANA', 'ANA', false, false, false, true, 0)
            """));

        Assert.Equal("23505", duplicate.SqlState);
        Assert.True(await Database.ScalarAsync<bool>("SELECT \"IsActive\" AND \"CanLogin\" AND NOT \"MustChangePassword\" FROM identity.users WHERE \"NormalizedUserName\" = 'ANA'"));
    }

    [Fact]
    public async Task ValidCredentialsSignInAndMeReturnsTheUser()
    {
        await CreateUserAsync("ana");
        using var client = Factory.CreateHttpsClient();

        using var login = await LoginAsync(client, "ana", Password);
        using var me = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Contains("__Host-DentalLab.Auth=", AuthTestSupport.SetCookie(login, AuthenticationConfiguration.CookieName), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var body = JsonDocument.Parse(await me.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("ana", body.GetProperty("userName").GetString());
        Assert.False(body.GetProperty("mustChangePassword").GetBoolean());
    }

    [Fact]
    public async Task UserNamesAreCaseInsensitive()
    {
        await CreateUserAsync("Ana");
        using var client = Factory.CreateHttpsClient();

        using var login = await LoginAsync(client, "ANA", Password);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Theory]
    [InlineData("wrong-password")]
    [InlineData("unknown-user")]
    [InlineData("inactive")]
    [InlineData("login-disabled")]
    public async Task EveryLoginFailureLooksTheSame(string scenario)
    {
        await CreateUserAsync("ana", user =>
        {
            user.IsActive = scenario != "inactive";
            user.CanLogin = scenario != "login-disabled";
        });
        using var client = Factory.CreateHttpsClient();

        var (userName, password) = scenario switch
        {
            "wrong-password" => ("ana", "not-the-password"),
            "unknown-user" => ("nobody", Password),
            _ => ("ana", Password), // inactive / login-disabled: even with the right password
        };
        using var login = await LoginAsync(client, userName, password);
        using var me = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(login, HttpStatusCode.Unauthorized, "invalid_credentials");
        Assert.Null(AuthTestSupport.SetCookie(login, AuthenticationConfiguration.CookieName));
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task LockoutAfterFiveFailuresLooksLikeAnyOtherFailure()
    {
        await CreateUserAsync("ana");
        using var client = Factory.CreateHttpsClient();

        for (var attempt = 0; attempt < IdentityConfiguration.MaxFailedAccessAttempts; attempt++)
        {
            using var failed = await LoginAsync(client, "ana", "not-the-password");
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using var locked = await LoginAsync(client, "ana", Password);

        await ProblemDetailsAssert.IsProblemAsync(locked, HttpStatusCode.Unauthorized, "invalid_credentials");
        var minutesLocked = await Database.ScalarAsync<double>(
            "SELECT (EXTRACT(EPOCH FROM (\"LockoutEnd\" - now())) / 60)::float8 FROM identity.users WHERE \"NormalizedUserName\" = 'ANA'");
        Assert.InRange(minutesLocked, 14, 15.1);
    }

    [Fact]
    public async Task LogoutEndsTheSession()
    {
        await CreateUserAsync("ana");
        using var client = Factory.CreateHttpsClient();
        using var login = await LoginAsync(client, "ana", Password);

        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client); // re-fetched after login (user-bound)
        using var logout = await AuthTestSupport.PostAsync(client, "/api/auth/logout", token);
        using var me = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task SessionSurvivesAnApplicationRestart()
    {
        await CreateUserAsync("ana");
        string authCookie;
        using (var client = Factory.CreateHttpsClient(handleCookies: false))
        {
            using var tokenResponse = await client.GetAsync(new Uri("/api/antiforgery/token", UriKind.Relative));
            var antiforgeryCookie = AuthTestSupport.CookiePair(AuthTestSupport.SetCookie(tokenResponse, AntiforgeryConfiguration.CookieName)!);
            var token = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString()!;
            using var login = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = JsonContent.Create(new { userName = "ana", password = Password }) };
            login.Headers.Add("Cookie", antiforgeryCookie);
            login.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
            using var loginResponse = await client.SendAsync(login);
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
            authCookie = AuthTestSupport.CookiePair(AuthTestSupport.SetCookie(loginResponse, AuthenticationConfiguration.CookieName)!);
        }

        await using var restarted = new TestApiFactory(Database.ConnectionString, _dataRoot);
        using var after = restarted.CreateHttpsClient(handleCookies: false);
        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        me.Headers.Add("Cookie", authCookie);
        using var response = await after.SendAsync(me);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task BootstrapAdministratorMustChangeThePasswordWhichThenReplacesTheOldOne()
    {
        var created = await BootstrapAsync("admin", "initial-secret");
        Assert.True(created.Succeeded);
        using var client = Factory.CreateHttpsClient();

        using var login = await LoginAsync(client, "admin", "initial-secret");
        Assert.True(JsonDocument.Parse(await login.Content.ReadAsStringAsync()).RootElement.GetProperty("mustChangePassword").GetBoolean());

        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        using var change = await AuthTestSupport.PostAsync(client, "/api/auth/change-password", token, new { currentPassword = "initial-secret", newPassword = "brand-new-secret" });
        using var me = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode); // the session continues after the change
        Assert.False(JsonDocument.Parse(await me.Content.ReadAsStringAsync()).RootElement.GetProperty("mustChangePassword").GetBoolean());

        using var fresh = Factory.CreateHttpsClient();
        using var oldPassword = await LoginAsync(fresh, "admin", "initial-secret");
        using var newPassword = await LoginAsync(fresh, "admin", "brand-new-secret");
        Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newPassword.StatusCode);
    }

    [Fact]
    public async Task ChangePasswordReportsErrorsByField()
    {
        await CreateUserAsync("ana");
        using var client = Factory.CreateHttpsClient();
        using var login = await LoginAsync(client, "ana", Password);
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);

        using var wrongCurrent = await AuthTestSupport.PostAsync(client, "/api/auth/change-password", token, new { currentPassword = "nope-nope", newPassword = "long-enough" });
        using var tooShort = await AuthTestSupport.PostAsync(client, "/api/auth/change-password", token, new { currentPassword = Password, newPassword = "12345" });

        var first = await ProblemDetailsAssert.IsProblemAsync(wrongCurrent, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(first.GetProperty("errors").TryGetProperty("currentPassword", out _));
        var second = await ProblemDetailsAssert.IsProblemAsync(tooShort, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(second.GetProperty("errors").TryGetProperty("newPassword", out _));
    }

    [Fact]
    public async Task BootstrapRunsOnlyOnAnEmptyDatabaseAndEnforcesThePasswordPolicy()
    {
        var tooShort = await BootstrapAsync("admin", "12345");
        var created = await BootstrapAsync("admin", "123456");
        var second = await BootstrapAsync("admin2", "another-secret");

        Assert.False(tooShort.Succeeded);
        Assert.True(created.Succeeded);
        Assert.False(second.Succeeded);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.users"));
        Assert.True(await Database.ScalarAsync<bool>("SELECT \"MustChangePassword\" FROM identity.users"));
    }

    [Fact]
    public async Task BootstrapCommandCreatesTheAdministratorWithoutPrintingThePassword()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [BootstrapAdminCommand.UserNameKey] = "admin",
            [BootstrapAdminCommand.PasswordKey] = "initial-secret",
        }).Build();
        using var output = new StringWriter();

        var exitCode = await BootstrapAdminCommand.RunAsync(Factory.Services, configuration, output);

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("initial-secret", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.users WHERE \"MustChangePassword\""));
    }

    private async Task CreateUserAsync(string userName, Action<ApplicationUser>? configure = null)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = userName };
        configure?.Invoke(user);
        var result = await users.CreateAsync(user, Password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
    }

    private async Task<AdminBootstrapResult> BootstrapAsync(string userName, string password)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AdminBootstrapper>().CreateAsync(userName, password);
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string userName, string password)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        return await AuthTestSupport.PostAsync(client, "/api/auth/login", token, new { userName, password });
    }
}
