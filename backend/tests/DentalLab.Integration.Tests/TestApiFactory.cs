using DentalLab.Api.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DentalLab.Integration.Tests;

/// <summary>
/// Hosts the API in memory in the dedicated "Testing" environment. Because it isn't Development,
/// developer user-secrets are never loaded, so a test can't pick up a developer's real connection
/// string. The data root and the connection string are always supplied explicitly.
/// </summary>
public sealed class TestApiFactory : WebApplicationFactory<Program>
{
    public const string EnvironmentName = "Testing";

    /// <summary>A connection string for tests that never touch the database (nothing listens on port 1).</summary>
    public const string UnusedConnectionString = "Host=127.0.0.1;Port=1;Database=dentallab_test_unused";

    private readonly string _connectionString;
    private readonly string _dataRoot;

    public TestApiFactory(string connectionString = UnusedConnectionString, string? dataRoot = null)
    {
        _connectionString = connectionString;
        _dataRoot = dataRoot ?? Path.Combine(Path.GetTempPath(), "dentallab-tests-data-root");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.UseEnvironment(EnvironmentName);
        builder.UseSetting(DataRootConfiguration.DataRootKey, _dataRoot);
        builder.UseSetting("ConnectionStrings:" + DatabaseConfiguration.ConnectionStringName, _connectionString);
    }
}
