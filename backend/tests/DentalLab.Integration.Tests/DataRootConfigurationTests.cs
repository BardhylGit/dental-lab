using DentalLab.Api.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace DentalLab.Integration.Tests;

/// <summary>Configuration rules from D028: configurable data root and the external secrets file.</summary>
public sealed class DataRootConfigurationTests : IDisposable
{
    private readonly string _tempDataRoot = Path.Combine(Path.GetTempPath(), "dentallab-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ExternalSecretsFileUnderDataRootIsLoaded()
    {
        // The production connection string comes only from the external secrets file (D028).
        var configDirectory = Directory.CreateDirectory(Path.Combine(_tempDataRoot, "config"));
        await File.WriteAllTextAsync(
            Path.Combine(configDirectory.FullName, DataRootConfiguration.SecretsFileName),
            $$"""
            {
              "T02Probe": "loaded-from-external-file",
              "ConnectionStrings": { "DentalLab": "{{TestApiFactory.UnusedConnectionString}}" },
              "Cors": { "AllowedOrigins": [ "{{TestApiFactory.TrustedOrigin}}" ] }
            }
            """);

        await using var baseFactory = new WebApplicationFactory<Program>();
        var factory = baseFactory.WithWebHostBuilder(builder => builder
            .UseEnvironment(Environments.Production)
            .UseSetting(DataRootConfiguration.DataRootKey, _tempDataRoot));

        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        Assert.Equal("loaded-from-external-file", configuration["T02Probe"]);
        Assert.Equal(TestApiFactory.UnusedConnectionString, configuration.GetConnectionString(DatabaseConfiguration.ConnectionStringName));
    }

    [Fact]
    public async Task StartupFailsOutsideDevelopmentWithoutDataRoot()
    {
        await using var baseFactory = new WebApplicationFactory<Program>();
        var factory = baseFactory.WithWebHostBuilder(builder => builder.UseEnvironment(Environments.Production));

        var exception = Record.Exception(() => factory.Services);

        Assert.NotNull(exception);
        Assert.Contains(DataRootConfiguration.DataRootKey, FullMessage(exception), StringComparison.Ordinal);
    }

    [Fact]
    public void RelativeDataRootIsRejectedOutsideDevelopment()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => DataRootConfiguration.ResolveDataRoot(Configuration("relative/data"), Environment(Environments.Production)));

        Assert.Contains("absolute", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DataRootInsideApplicationDirectoryIsRejectedOutsideDevelopment()
    {
        var contentRoot = Path.Combine(_tempDataRoot, "app");

        var exception = Assert.Throws<InvalidOperationException>(
            () => DataRootConfiguration.ResolveDataRoot(
                Configuration(Path.Combine(contentRoot, "data")),
                Environment(Environments.Production, contentRoot)));

        Assert.Contains("application directory", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AbsoluteDataRootOutsideApplicationDirectoryIsAccepted()
    {
        var contentRoot = Path.Combine(_tempDataRoot, "app");
        var dataRoot = Path.Combine(_tempDataRoot, "data");

        var resolved = DataRootConfiguration.ResolveDataRoot(Configuration(dataRoot), Environment(Environments.Production, contentRoot));

        Assert.Equal(Path.GetFullPath(dataRoot), resolved);
    }

    [Fact]
    public void RelativeDataRootResolvesAgainstContentRootInDevelopment()
    {
        var contentRoot = Path.Combine(_tempDataRoot, "app");

        var resolved = DataRootConfiguration.ResolveDataRoot(Configuration("../.data"), Environment(Environments.Development, contentRoot));

        Assert.Equal(Path.GetFullPath(Path.Combine(_tempDataRoot, ".data")), resolved);
    }

    [Fact]
    public void MissingDataRootIsAllowedInDevelopment()
    {
        var resolved = DataRootConfiguration.ResolveDataRoot(Configuration(null), Environment(Environments.Development));

        Assert.Null(resolved);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDataRoot))
        {
            Directory.Delete(_tempDataRoot, recursive: true);
        }
    }

    private static IConfiguration Configuration(string? dataRoot) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [DataRootConfiguration.DataRootKey] = dataRoot })
            .Build();

    private static TestHostEnvironment Environment(string name, string? contentRoot = null) =>
        new(name, contentRoot ?? Path.GetTempPath());

    private static string FullMessage(Exception exception)
    {
        var messages = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join(" | ", messages);
    }

    private sealed class TestHostEnvironment(string environmentName, string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "DentalLab.Api";

        public string ContentRootPath { get; set; } = contentRootPath;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
