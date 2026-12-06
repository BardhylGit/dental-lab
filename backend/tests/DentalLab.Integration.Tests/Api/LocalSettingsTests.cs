using System.Reflection;
using DentalLab.Api.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.CommandLine;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DentalLab.Integration.Tests.Api;

/// <summary>
/// appsettings.Local.json (Development only) and the design-time DbContext factory (D028, 2026-12-06).
/// Every test works in its own temporary folder; no database is contacted.
/// </summary>
public sealed class LocalSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dentallab-local-settings-" + Guid.NewGuid().ToString("N"));

    // The API's content root; the data root is a sibling (_root/data), never inside it.
    private readonly string _app;

    public LocalSettingsTests()
    {
        _app = Path.Combine(_root, "app");
        Directory.CreateDirectory(_app);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // ---- Precedence of the shared helper -------------------------------------------------------

    [Fact]
    public void LocalSettingsOverrideAppSettingsAndUserSecretsButNotEnvironmentOrCommandLine()
    {
        var probe = "LocalProbe" + Guid.NewGuid().ToString("N");
        WriteJson(LocalSettingsConfiguration.FileName, $$"""{ "{{probe}}": { "Files": "local", "Env": "local", "Cmd": "local" } }""");
        Environment.SetEnvironmentVariable($"{probe}__Env", "environment");
        try
        {
            var builder = new ConfigurationBuilder();
            builder.Add(Memory(probe, "appsettings"));
            builder.Add(Memory(probe, "development"));
            builder.Add(Memory(probe, "user-secrets"));
            builder.Add(new EnvironmentVariablesConfigurationSource());
            builder.Add(new CommandLineConfigurationSource { Args = [$"--{probe}:Cmd=command-line"] });

            var configuration = builder.AddDentalLabLocalSettings(Environments.Development, _app).Build();

            Assert.Equal("local", configuration[$"{probe}:Files"]);
            Assert.Equal("environment", configuration[$"{probe}:Env"]);
            Assert.Equal("command-line", configuration[$"{probe}:Cmd"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable($"{probe}__Env", null);
        }
    }

    [Fact]
    public void WithoutEnvironmentVariablesLocalSettingsGoBeforeTheLastCommandLineSource()
    {
        WriteJson(LocalSettingsConfiguration.FileName, """{ "Probe": { "Files": "local", "Cmd": "local" } }""");
        var builder = new ConfigurationBuilder();
        builder.Add(new CommandLineConfigurationSource { Args = ["--Probe:Files=host-command-line"] });
        builder.Add(new MemoryConfigurationSource { InitialData = new Dictionary<string, string?> { ["Probe:Files"] = "appsettings" } });
        builder.Add(new CommandLineConfigurationSource { Args = ["--Probe:Cmd=command-line"] });

        var configuration = builder.AddDentalLabLocalSettings(Environments.Development, _app).Build();

        Assert.Equal("local", configuration["Probe:Files"]);
        Assert.Equal("command-line", configuration["Probe:Cmd"]);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Testing")]
    [InlineData("Staging")]
    public void LocalSettingsAreNotAddedOutsideDevelopment(string environment)
    {
        WriteJson(LocalSettingsConfiguration.FileName, """{ "Probe": "local" }""");
        var builder = new ConfigurationBuilder();

        builder.AddDentalLabLocalSettings(environment, _app);

        Assert.Empty(builder.Sources);
        Assert.Null(builder.Build()["Probe"]);
    }

    [Fact]
    public void LocalSettingsFileIsOptional()
    {
        var configuration = new ConfigurationBuilder().AddDentalLabLocalSettings(Environments.Development, _app).Build();

        Assert.Empty(configuration.AsEnumerable());
    }

    // ---- The API host --------------------------------------------------------------------------

    [Fact]
    public async Task ApiLoadsLocalSettingsInDevelopmentAboveTheAppSettingsFiles()
    {
        WriteJson("appsettings.json", """{ "Probe": { "Shared": "appsettings", "Dev": "appsettings", "Local": "appsettings" } }""");
        WriteJson("appsettings.Development.json", """{ "Probe": { "Dev": "development", "Local": "development" } }""");
        WriteJson(LocalSettingsConfiguration.FileName, """{ "Probe": { "Local": "local" } }""");

        IReadOnlyList<IConfigurationSource> sources = [];
        await using var factory = ApiWithContentRoot(Environments.Development, inspectSources: found => sources = found);
        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        // The documented order: user-secrets < appsettings.Local.json < environment variables < command line.
        var userSecrets = sources.ToList().FindIndex(source => IsUserSecrets(source));
        var local = sources.ToList().FindIndex(source => IsLocalSettings(source));
        var environmentVariables = sources.ToList().FindLastIndex(source => source is EnvironmentVariablesConfigurationSource { Prefix: null or "" });
        var commandLine = sources.ToList().FindLastIndex(source => source is CommandLineConfigurationSource);
        Assert.True(userSecrets >= 0 && local > userSecrets, "appsettings.Local.json must override user-secrets.");
        Assert.True(environmentVariables > local, "Environment variables must override appsettings.Local.json.");
        Assert.True(commandLine > local, "The command line must override appsettings.Local.json.");

        Assert.Equal("appsettings", configuration["Probe:Shared"]);
        Assert.Equal("development", configuration["Probe:Dev"]);
        Assert.Equal("local", configuration["Probe:Local"]);
    }

    [Fact]
    public async Task ApiStartsInDevelopmentWithoutALocalSettingsFile()
    {
        await using var factory = ApiWithContentRoot(Environments.Development);

        Assert.NotNull(factory.Services.GetRequiredService<IConfiguration>());
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Testing")]
    public async Task ApiIgnoresLocalSettingsOutsideDevelopment(string environment)
    {
        WriteJson(LocalSettingsConfiguration.FileName, """{ "Probe": { "Local": "local" } }""");

        await using var factory = ApiWithContentRoot(environment);
        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        Assert.Null(configuration["Probe:Local"]);
    }

    [Fact]
    public async Task ProductionKeepsReadingTheExternalSecretsFile()
    {
        var dataRoot = Path.Combine(_root, "data");
        Directory.CreateDirectory(Path.Combine(dataRoot, "config"));
        await File.WriteAllTextAsync(Path.Combine(dataRoot, "config", DataRootConfiguration.SecretsFileName), """{ "Probe": { "Secrets": "external" } }""");
        WriteJson(LocalSettingsConfiguration.FileName, """{ "Probe": { "Secrets": "local" } }""");

        await using var factory = ApiWithContentRoot(Environments.Production, dataRoot);
        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        Assert.Equal("external", configuration["Probe:Secrets"]);
    }

    // ---- Design-time factory -------------------------------------------------------------------

    [Fact]
    public void DesignTimeReadsTheConnectionStringFromLocalSettingsInDevelopment()
    {
        WriteJson("appsettings.json", """{ "ConnectionStrings": { "DentalLab": "Host=from-appsettings" } }""");
        WriteJson("appsettings.Development.json", """{ "ConnectionStrings": { "DentalLab": "Host=from-development" } }""");
        WriteJson(LocalSettingsConfiguration.FileName, """{ "ConnectionStrings": { "DentalLab": "Host=from-local" } }""");

        var configuration = DentalLabDbContextFactory.BuildConfiguration(["--environment", "Development"], _app, NoUserSecrets);

        Assert.Equal("Host=from-local", configuration.GetConnectionString("DentalLab"));
    }

    [Fact]
    public void DesignTimeCommandLineOverridesLocalSettings()
    {
        WriteJson(LocalSettingsConfiguration.FileName, """{ "ConnectionStrings": { "DentalLab": "Host=from-local" } }""");

        var configuration = DentalLabDbContextFactory.BuildConfiguration(
            ["--environment", "Development", "--ConnectionStrings:DentalLab=Host=from-command-line"],
            _app,
            NoUserSecrets);

        Assert.Equal("Host=from-command-line", configuration.GetConnectionString("DentalLab"));
    }

    [Fact]
    public void DesignTimeIgnoresLocalSettingsOutsideDevelopment()
    {
        WriteJson("appsettings.Production.json", """{ "ConnectionStrings": { "DentalLab": "Host=from-production-file" } }""");
        WriteJson(LocalSettingsConfiguration.FileName, """{ "ConnectionStrings": { "DentalLab": "Host=from-local" } }""");

        var configuration = DentalLabDbContextFactory.BuildConfiguration(["--environment", "Production"], _app, NoUserSecrets);

        Assert.Equal("Host=from-production-file", configuration.GetConnectionString("DentalLab"));
    }

    [Fact]
    public void DesignTimeContextUsesTheConfiguredConnectionWithoutConnecting()
    {
        // Nothing listens on port 1: building the context and generating SQL must not connect.
        var configuration = InMemory(("ConnectionStrings:DentalLab", "Host=127.0.0.1;Port=1;Database=dentallab_design_time"));

        using var context = DentalLabDbContextFactory.Create(configuration);

        Assert.Equal("Host=127.0.0.1;Port=1;Database=dentallab_design_time", context.Database.GetConnectionString());
        Assert.Contains("identity", context.Database.GenerateCreateScript(), StringComparison.Ordinal);
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", context.Database.ProviderName);
    }

    [Fact]
    public void WithoutAConnectionStringModelCommandsWorkAndConnectingFailsClearly()
    {
        using var context = DentalLabDbContextFactory.Create(new ConfigurationBuilder().Build());

        Assert.False(context.Database.HasPendingModelChanges()); // like "migrations add" / "script"
        Assert.NotEmpty(context.Database.GetMigrations());

        var exception = Assert.Throws<InvalidOperationException>(() => context.Database.OpenConnection());
        Assert.Equal(DentalLabDbContextFactory.MissingConnectionStringMessage, exception.Message);
        Assert.Contains("ConnectionStrings:DentalLab", exception.Message, StringComparison.Ordinal);
        Assert.Contains(LocalSettingsConfiguration.FileName, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExplicitConnectionOverrideReplacesTheConfiguredOne()
    {
        // dotnet ef --connection sets the connection string on the created context.
        using var configured = DentalLabDbContextFactory.Create(InMemory(("ConnectionStrings:DentalLab", "Host=from-configuration")));
        using var unconfigured = DentalLabDbContextFactory.Create(new ConfigurationBuilder().Build());

        configured.Database.SetConnectionString("Host=from-connection-option");
        unconfigured.Database.SetConnectionString("Host=from-connection-option");

        Assert.Equal("Host=from-connection-option", configured.Database.GetConnectionString());
        Assert.Equal("Host=from-connection-option", unconfigured.Database.GetConnectionString());
    }

    [Theory]
    [InlineData(new[] { "--environment", "Staging" }, "Production", "Testing", "Staging")]
    [InlineData(new string[0], "Production", "Testing", "Production")]
    [InlineData(new string[0], null, "Testing", "Testing")]
    [InlineData(new string[0], null, null, "Development")]
    public void DesignTimeEnvironmentResolution(string[] args, string? aspNetCore, string? dotnet, string expected)
    {
        var variables = new Dictionary<string, string?> { ["ASPNETCORE_ENVIRONMENT"] = aspNetCore, ["DOTNET_ENVIRONMENT"] = dotnet };

        Assert.Equal(expected, DentalLabDbContextFactory.ResolveEnvironmentName(args, name => variables.GetValueOrDefault(name)));
    }

    [Fact]
    public void ApiProjectIsFoundFromTheBackendFolderAndFromProjectFolders()
    {
        var backend = FindBackendRoot();
        var api = Path.Combine(backend, "src", "DentalLab.Api");

        Assert.Equal(api, DentalLabDbContextFactory.FindApiProjectDirectory(backend));
        Assert.Equal(api, DentalLabDbContextFactory.FindApiProjectDirectory(api));
        Assert.Equal(api, DentalLabDbContextFactory.FindApiProjectDirectory(Path.Combine(backend, "src", "DentalLab.Infrastructure")));
        Assert.Equal(api, DentalLabDbContextFactory.FindApiProjectDirectory(Path.Combine(api, "bin", "Debug", "net9.0")));
        Assert.Null(DentalLabDbContextFactory.FindApiProjectDirectory(_root));
    }

    // ---- Helpers ---------------------------------------------------------------------------------

    // In Development the host would also read the developer's real user-secrets (the API's UserSecretsId);
    // that source is removed so these tests never see a developer's configuration.
    private TestApiFactory ApiWithContentRoot(
        string environment,
        string? dataRoot = null,
        Action<IReadOnlyList<IConfigurationSource>>? inspectSources = null) =>
        new(
            dataRoot: dataRoot ?? Path.Combine(_root, "data"),
            environment: environment,
            configureWebHost: builder => builder
                .UseContentRoot(_app)
                .ConfigureAppConfiguration((_, configuration) =>
                {
                    inspectSources?.Invoke([.. configuration.Sources]);
                    configuration.Sources.Where(IsUserSecrets).ToList().ForEach(source => configuration.Sources.Remove(source));
                }));

    private static bool IsUserSecrets(IConfigurationSource source) =>
        source is JsonConfigurationSource { Path: var path } && string.Equals(path, "secrets.json", StringComparison.OrdinalIgnoreCase);

    private static bool IsLocalSettings(IConfigurationSource source) =>
        source is JsonConfigurationSource { Path: var path } && path is not null
        && string.Equals(Path.GetFileName(path), LocalSettingsConfiguration.FileName, StringComparison.OrdinalIgnoreCase);

    // An assembly without a UserSecretsId: the design-time factory then reads no user-secrets store.
    private static readonly Assembly NoUserSecrets = typeof(LocalSettingsTests).Assembly;

    private void WriteJson(string fileName, string json) => File.WriteAllText(Path.Combine(_app, fileName), json);

    private static MemoryConfigurationSource Memory(string probe, string value) => new()
    {
        InitialData = new Dictionary<string, string?>
        {
            [$"{probe}:Files"] = value,
            [$"{probe}:Env"] = value,
            [$"{probe}:Cmd"] = value,
        },
    };

    private static IConfiguration InMemory(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)))
            .Build();

    private static string FindBackendRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DentalLab.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("DentalLab.sln not found.");
    }
}
