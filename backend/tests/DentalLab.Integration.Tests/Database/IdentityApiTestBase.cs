using System.Net;
using System.Text.Json;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Base for the T07 API tests: a fresh, fully migrated PostgreSQL database (Testcontainers) and the
/// real API for every test, plus helpers that sign users in and call the API like the SPA does.
/// </summary>
public abstract class IdentityApiTestBase : IAsyncLifetime, IDisposable
{
    protected const string Password = IdentityTestData.Password;

    private readonly PostgresServerFixture _server;
    private readonly string _dataRoot = Path.Combine(Path.GetTempPath(), "dentallab-identity-" + Guid.NewGuid().ToString("N"));
    private readonly List<HttpClient> _clients = [];
    private TestDatabase? _database;
    private TestApiFactory? _factory;

    protected IdentityApiTestBase(PostgresServerFixture server)
    {
        _server = server;
    }

    protected TestDatabase Database => _database ?? throw new InvalidOperationException("Not initialized.");

    protected TestApiFactory Factory => _factory ?? throw new InvalidOperationException("Not initialized.");

    /// <summary>The API's data root for this test (files are written under it).</summary>
    protected string DataRoot => _dataRoot;

    public async Task InitializeAsync()
    {
        _database = await _server.CreateDatabaseAsync();
        await _database.MigrateAsync();
        _factory = new TestApiFactory(_database.ConnectionString, _dataRoot);
    }

    public void Dispose()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        _factory?.Dispose();
        GC.SuppressFinalize(this);
    }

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

    protected Task<Guid> CreateRoleAsync(string name, params string[] permissions) =>
        IdentityTestData.CreateRoleAsync(Factory.Services, name, permissions);

    protected Task<Guid> CreateUserAsync(string userName, Guid roleId, Action<Infrastructure.Identity.ApplicationUser>? configure = null) =>
        IdentityTestData.CreateUserAsync(Factory.Services, userName, roleId, configure);

    /// <summary>A user whose role grants the whole catalog (an eligible administrator).</summary>
    protected async Task<Guid> CreateAdministratorAsync(string userName)
    {
        var roleId = await CreateRoleAsync("Admins " + userName, [.. Permissions.All]);
        return await CreateUserAsync(userName, roleId);
    }

    /// <summary>A new HTTPS client signed in as the user (asserts the login succeeded).</summary>
    protected async Task<HttpClient> SignInAsync(string userName, string password = Password)
    {
        var client = NewClient();
        using var login = await IdentityTestData.LoginAsync(client, userName, password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return client;
    }

    protected HttpClient NewClient()
    {
        var client = Factory.CreateHttpsClient();
        _clients.Add(client);
        return client;
    }

    protected static Task<HttpResponseMessage> GetAsync(HttpClient client, string path) =>
        client.GetAsync(new Uri(path, UriKind.Relative));

    /// <summary>A state-changing request with a freshly fetched antiforgery token, like the SPA.</summary>
    protected static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        return await AuthTestSupport.SendAsync(client, method, path, token, body);
    }

    protected static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    protected static async Task<JsonElement> GetJsonAsync(HttpClient client, string path, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await GetAsync(client, path);
        Assert.Equal(expected, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>PUT /api/users/{id} with the user's current values, changed by <paramref name="change"/>.</summary>
    protected static async Task<HttpResponseMessage> UpdateUserAsync(HttpClient admin, Guid userId, Func<Dictionary<string, object?>, Dictionary<string, object?>>? change = null)
    {
        var current = await GetJsonAsync(admin, $"/api/users/{userId}");
        var body = new Dictionary<string, object?>
        {
            ["fullName"] = current.GetProperty("fullName").GetString(),
            ["email"] = current.GetProperty("email").ValueKind == JsonValueKind.Null ? null : current.GetProperty("email").GetString(),
            ["roleId"] = current.GetProperty("role").GetProperty("id").GetGuid(),
            ["isActive"] = current.GetProperty("isActive").GetBoolean(),
            ["canLogin"] = current.GetProperty("canLogin").GetBoolean(),
            ["version"] = current.GetProperty("version").GetUInt32(),
        };
        return await SendAsync(admin, HttpMethod.Put, $"/api/users/{userId}", change is null ? body : change(body));
    }

    /// <summary>PUT /api/roles/{id} with the role's current name and description and the given permissions.</summary>
    protected static async Task<HttpResponseMessage> SetRolePermissionsAsync(HttpClient admin, Guid roleId, params string[] permissions)
    {
        var current = await GetJsonAsync(admin, $"/api/roles/{roleId}");
        return await SendAsync(admin, HttpMethod.Put, $"/api/roles/{roleId}", new
        {
            name = current.GetProperty("name").GetString(),
            description = current.GetProperty("description").ValueKind == JsonValueKind.Null ? null : current.GetProperty("description").GetString(),
            permissions,
            version = current.GetProperty("version").GetUInt32(),
        });
    }
}
