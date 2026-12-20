using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using DentalLab.Api.Configuration;
using DentalLab.Api.Settings;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Settings;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The administrators' operations alert (T34, D031): <c>GET /api/settings/operations-status</c> reads the
/// status files the scheduled scripts write under <c>{DataRoot}/status</c>. Settings.Manage only; codes
/// and times only; invalid files are reported as unreadable, never echoed.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class OperationsStatusTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private const string Path = "/api/settings/operations-status";

    private string StatusDirectory => System.IO.Path.Combine(DataRoot, "status");

    private TestApiFactory Monitored(params (string Key, string Value)[] extra)
    {
        var settings = new Dictionary<string, string?>
        {
            [CorsConfiguration.AllowedOriginsKey + ":0"] = TestApiFactory.TrustedOrigin,
            [SettingsConfiguration.OperationsStatusEnabledKey] = "true",
        };
        foreach (var (key, value) in extra)
        {
            settings[key] = value;
        }

        return new TestApiFactory(Database.ConnectionString, DataRoot, settings: settings);
    }

    private static async Task<HttpClient> SignInAsync(TestApiFactory factory, string userName)
    {
        var client = factory.CreateHttpsClient();
        using var login = await IdentityTestData.LoginAsync(client, userName, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return client;
    }

    private static string Utc(DateTime value) => value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private void WriteStatus(string task, string outcome, DateTime? lastSuccess, string? code = null, params string[] warnings)
    {
        Directory.CreateDirectory(StatusDirectory);
        var now = DateTime.UtcNow;
        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["task"] = task,
            ["outcome"] = outcome,
            ["startedAtUtc"] = Utc(now.AddMinutes(-10)),
            ["finishedAtUtc"] = Utc(now.AddMinutes(-5)),
            ["code"] = code,
            ["warnings"] = warnings,
            ["lastSuccessAtUtc"] = lastSuccess is null ? null : Utc(lastSuccess.Value),
            ["lastSuccessStartedAtUtc"] = null,
            ["lastSuccessSnapshotId"] = "0123abcd",
        });
        File.WriteAllText(System.IO.Path.Combine(StatusDirectory, task + ".json"), json, new UTF8Encoding(false));
    }

    private static JsonElement Task(JsonElement response, string task) =>
        response.GetProperty("tasks").EnumerateArray().Single(t => t.GetProperty("task").GetString() == task);

    [Fact]
    public async Task TheStatusRequiresSettingsManage()
    {
        await CreateAdministratorAsync("admin");
        var role = await CreateRoleAsync("Pa cilësime", [.. Permissions.All.Where(permission => permission != Permissions.SettingsManage)]);
        await CreateUserAsync("other", role);
        using var factory = Monitored();

        using var anonymous = await factory.CreateHttpsClient().GetAsync(new Uri(Path, UriKind.Relative));
        await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");

        using var other = await SignInAsync(factory, "other");
        using var forbidden = await other.GetAsync(new Uri(Path, UriKind.Relative));
        await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task WithoutMonitoringTheStatusIsNotMonitored()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        var status = await GetJsonAsync(admin, Path);

        Assert.False(status.GetProperty("monitored").GetBoolean());
        Assert.Equal("ok", status.GetProperty("overall").GetString());
        Assert.Equal(0, status.GetProperty("tasks").GetArrayLength());
    }

    [Fact]
    public async Task NoStatusFilesMeansEveryTaskIsMissing()
    {
        await CreateAdministratorAsync("admin");
        using var factory = Monitored();
        using var admin = await SignInAsync(factory, "admin");

        var status = await GetJsonAsync(admin, Path);

        Assert.True(status.GetProperty("monitored").GetBoolean());
        Assert.Equal("error", status.GetProperty("overall").GetString());
        Assert.Equal(["backup", "repository", "maintenance"], status.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("task").GetString()));
        Assert.All(status.GetProperty("tasks").EnumerateArray(), t => Assert.Equal("missing", t.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task RecentSuccessesAreOkAndWarningsAreShown()
    {
        await CreateAdministratorAsync("admin");
        WriteStatus("backup", "succeeded", DateTime.UtcNow.AddHours(-3));
        WriteStatus("repository", "succeeded", DateTime.UtcNow.AddDays(-5));
        WriteStatus("maintenance", "succeeded", DateTime.UtcNow.AddHours(-1), null, "disk_space_low", "certificate_expiring");
        using var factory = Monitored();
        using var admin = await SignInAsync(factory, "admin");

        var status = await GetJsonAsync(admin, Path);

        Assert.Equal("warning", status.GetProperty("overall").GetString());
        Assert.Equal("ok", Task(status, "backup").GetProperty("state").GetString());
        Assert.Equal("ok", Task(status, "repository").GetProperty("state").GetString());
        var maintenance = Task(status, "maintenance");
        Assert.Equal("warning", maintenance.GetProperty("state").GetString());
        Assert.Equal(["certificate_expiring", "disk_space_low"], maintenance.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Order());
    }

    [Fact]
    public async Task AFailedBackupShowsItsCodeAndTheLastSuccess()
    {
        await CreateAdministratorAsync("admin");
        var lastSuccess = DateTime.UtcNow.AddHours(-30);
        WriteStatus("backup", "failed", lastSuccess, "repository_unavailable");
        WriteStatus("repository", "succeeded", DateTime.UtcNow.AddDays(-1));
        WriteStatus("maintenance", "succeeded", DateTime.UtcNow.AddHours(-1));
        using var factory = Monitored();
        using var admin = await SignInAsync(factory, "admin");

        var status = await GetJsonAsync(admin, Path);

        Assert.Equal("error", status.GetProperty("overall").GetString());
        var backup = Task(status, "backup");
        Assert.Equal("failed", backup.GetProperty("state").GetString());
        Assert.Equal("repository_unavailable", backup.GetProperty("code").GetString());
        Assert.Equal(Utc(lastSuccess), Utc(backup.GetProperty("lastSuccessAtUtc").GetDateTime()));
    }

    [Fact]
    public async Task AnOldSuccessIsOverdueUsingTheConfiguredInterval()
    {
        await CreateAdministratorAsync("admin");
        WriteStatus("backup", "succeeded", DateTime.UtcNow.AddHours(-27));
        WriteStatus("repository", "succeeded", DateTime.UtcNow.AddDays(-9));
        WriteStatus("maintenance", "succeeded", DateTime.UtcNow.AddHours(-27));
        using var factory = Monitored((SettingsConfiguration.MaintenanceMaxAgeKey, "48"));
        using var admin = await SignInAsync(factory, "admin");

        var status = await GetJsonAsync(admin, Path);

        Assert.Equal("overdue", Task(status, "backup").GetProperty("state").GetString());
        Assert.Equal("overdue", Task(status, "repository").GetProperty("state").GetString());
        Assert.Equal("ok", Task(status, "maintenance").GetProperty("state").GetString());
    }

    [Fact]
    public async Task InvalidFilesAreUnreadableAndNeverEchoed()
    {
        await CreateAdministratorAsync("admin");
        Directory.CreateDirectory(StatusDirectory);
        const string Marker = "C:\\secret\\path Passw0rd";
        File.WriteAllText(System.IO.Path.Combine(StatusDirectory, "backup.json"), "{ \"task\": \"backup\", \"outcome\": \"failed\", \"startedAtUtc\": \"2026-12-20T01:30:00Z\", \"finishedAtUtc\": \"2026-12-20T01:31:00Z\", \"code\": \"" + Marker.Replace("\\", "\\\\", StringComparison.Ordinal) + "\" }");
        File.WriteAllText(System.IO.Path.Combine(StatusDirectory, "repository.json"), "not json " + Marker);
        File.WriteAllText(System.IO.Path.Combine(StatusDirectory, "maintenance.json"), new string(' ', (int)OperationsStatusReader.MaxFileBytes + 1));
        using var factory = Monitored();
        using var admin = await SignInAsync(factory, "admin");

        using var response = await admin.GetAsync(new Uri(Path, UriKind.Relative));
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Passw0rd", text, StringComparison.Ordinal);
        var status = JsonDocument.Parse(text).RootElement;
        Assert.All(status.GetProperty("tasks").EnumerateArray(), t => Assert.Equal("unreadable", t.GetProperty("state").GetString()));
        Assert.DoesNotContain(factory.Logs.Events, e => e.RenderMessage(CultureInfo.InvariantCulture).Contains("Passw0rd", StringComparison.Ordinal));
        Assert.Contains(factory.Logs.Events, e => e.MessageTemplate.Text.Contains("operations status file", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStatusFileOfAnotherTaskIsUnreadable()
    {
        await CreateAdministratorAsync("admin");
        WriteStatus("repository", "succeeded", DateTime.UtcNow);
        File.Copy(System.IO.Path.Combine(StatusDirectory, "repository.json"), System.IO.Path.Combine(StatusDirectory, "backup.json"));
        using var factory = Monitored();
        using var admin = await SignInAsync(factory, "admin");

        var status = await GetJsonAsync(admin, Path);

        Assert.Equal("unreadable", Task(status, "backup").GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("100000")]
    public async Task AnInvalidIntervalStopsTheStartup(string hours)
    {
        await CreateAdministratorAsync("admin");
        using var factory = Monitored((SettingsConfiguration.BackupMaxAgeKey, hours));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateHttpsClient());

        Assert.Contains(SettingsConfiguration.BackupMaxAgeKey, exception.ToString(), StringComparison.Ordinal);
    }
}
