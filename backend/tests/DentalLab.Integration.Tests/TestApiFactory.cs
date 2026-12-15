using DentalLab.Api.Configuration;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;
using FluentValidation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;

namespace DentalLab.Integration.Tests;

/// <summary>
/// Hosts the API in memory, by default in the dedicated "Testing" environment. Because that isn't
/// Development, developer user-secrets are never loaded, so a test can't pick up a developer's real
/// connection string. The data root, the connection string and the CORS origin are always supplied
/// explicitly. Test-only probe endpoints (<see cref="TestProbeController"/>) and an in-memory log sink
/// are added; they never exist in the application itself.
/// </summary>
public sealed class TestApiFactory : WebApplicationFactory<Program>
{
    public const string EnvironmentName = "Testing";

    /// <summary>A connection string for tests that never touch the database (nothing listens on port 1).</summary>
    public const string UnusedConnectionString = "Host=127.0.0.1;Port=1;Database=dentallab_test_unused";

    /// <summary>The frontend origin trusted by default in tests.</summary>
    public const string TrustedOrigin = "https://dentallab.test";

    private readonly string _connectionString;
    private readonly string _dataRoot;
    private readonly string _environment;
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _configureServices;
    private readonly Action<IWebHostBuilder>? _configureWebHost;

    public TestApiFactory(
        string connectionString = UnusedConnectionString,
        string? dataRoot = null,
        string environment = EnvironmentName,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configureServices = null,
        Action<IWebHostBuilder>? configureWebHost = null)
    {
        _connectionString = connectionString;
        _dataRoot = dataRoot ?? Path.Combine(Path.GetTempPath(), "dentallab-tests-data-root");
        _environment = environment;
        _settings = settings ?? new Dictionary<string, string?> { [CorsConfiguration.AllowedOriginsKey + ":0"] = TrustedOrigin };
        _configureServices = configureServices;
        _configureWebHost = configureWebHost;
    }

    /// <summary>
    /// An HTTPS client (like the browser against the real site), so Secure cookies are kept and sent.
    /// Redirects are never followed, so a redirect would be visible to the test.
    /// </summary>
    public HttpClient CreateHttpsClient(bool handleCookies = true) =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
            HandleCookies = handleCookies,
        });

    /// <summary>Every log event written by the hosted API (after redaction).</summary>
    public CollectingLogSink Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.UseEnvironment(_environment);
        builder.UseSetting(DataRootConfiguration.DataRootKey, _dataRoot);
        builder.UseSetting("ConnectionStrings:" + DatabaseConfiguration.ConnectionStringName, _connectionString);

        // The PDF recovery loop (T19) is off unless a test turns it on through its settings.
        builder.UseSetting(DentalLab.Api.Documents.DocumentsConfiguration.RecoveryEnabledKey, "false");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            if (_connectionString == UnusedConnectionString)
            {
                // Database-free tests sign in synthetic users (TestAuthController); the per-request
                // account check (T07) then reads this stub instead of PostgreSQL.
                services.AddScoped<IUserAccessReader, DatabaseFreeUserAccessReader>();
            }

            services.AddControllers().AddApplicationPart(typeof(TestProbeController).Assembly);
            services.AddValidatorsFromAssemblyContaining<TestProbeController>();
            services.AddSingleton<ILogEventSink>(Logs);
            services.Configure<AuthorizationOptions>(options =>
                options.AddPolicy(TestAuthController.NeverAllowedPolicy, policy => policy.RequireClaim("test-claim-nobody-has")));
            _configureServices?.Invoke(services);
        });

        _configureWebHost?.Invoke(builder);
    }

    /// <summary>
    /// For database-free tests only: every signed-in synthetic user is an active account with
    /// application access, no pending password change and no permissions (no security stamp, like
    /// the synthetic cookie).
    /// </summary>
    private sealed class DatabaseFreeUserAccessReader : IUserAccessReader
    {
        public Task<UserAccess?> FindAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<UserAccess?>(new UserAccess(
                userId,
                TestAuthController.UserName,
                TestAuthController.UserName,
                SecurityStamp: null,
                IsActive: true,
                CanLogin: true,
                MustChangePassword: false,
                RoleId: Guid.Empty,
                RoleName: "test",
                Permissions: new HashSet<string>(StringComparer.Ordinal)));
    }
}
