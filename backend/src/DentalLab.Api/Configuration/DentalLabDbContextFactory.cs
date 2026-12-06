using System.Data.Common;
using System.Reflection;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DentalLab.Api.Configuration;

/// <summary>
/// Design-time factory used by <c>dotnet ef</c> (migrations add/list/script/bundle, database update)
/// with <c>--startup-project src/DentalLab.Api</c>. It reads <c>ConnectionStrings:DentalLab</c> with
/// the same development precedence as the API host:
/// <c>appsettings.json</c> &lt; <c>appsettings.{Environment}.json</c> &lt; user-secrets (Development) &lt;
/// <c>appsettings.Local.json</c> (Development) &lt; environment variables &lt; command-line arguments
/// (passed after <c>--</c>). Where a command supports it (<c>database update</c>, <c>migrations list</c>
/// and the migration bundle executable), an explicit <c>--connection</c> overrides everything.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The environment comes from <c>--environment</c> (after <c>--</c>), then
/// <c>ASPNETCORE_ENVIRONMENT</c>, then <c>DOTNET_ENVIRONMENT</c>, and defaults to Development, like EF
/// Core's own design-time host. Launch profiles are not used.</item>
/// <item>The configuration files are read from the API project folder, found from the tool's output
/// folder or the current directory, so it works from <c>backend/</c> or a project folder.</item>
/// <item>It never connects to construct the context. Without a connection string, model-only commands
/// (migrations add, script) still work, and the first attempt to open a connection fails with an
/// explanation. Connection strings are never printed.</item>
/// <item>The production secrets file under the data root is not read: deployments pass the connection
/// explicitly to the migration bundle (D030).</item>
/// </list>
/// </remarks>
public sealed class DentalLabDbContextFactory : IDesignTimeDbContextFactory<DentalLabDbContext>
{
    public const string ApiProjectName = "DentalLab.Api";

    public DentalLabDbContext CreateDbContext(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var apiProjectDirectory = FindApiProjectDirectory(AppContext.BaseDirectory, Directory.GetCurrentDirectory());
        return Create(BuildConfiguration(args, apiProjectDirectory));
    }

    /// <summary>Creates the context from configuration; no connection is opened.</summary>
    public static DentalLabDbContext Create(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(PersistenceServiceCollectionExtensions.ConnectionStringName);
        var options = new DbContextOptionsBuilder<DentalLabDbContext>();

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            options.UseNpgsql(PersistenceServiceCollectionExtensions.ConfigureNpgsql)
                .AddInterceptors(new MissingConnectionStringGuard());
        }
        else
        {
            options.UseNpgsql(connectionString, PersistenceServiceCollectionExtensions.ConfigureNpgsql);
        }

        return new DentalLabDbContext(options.Options);
    }

    /// <summary>Builds the design-time configuration (see the class remarks for the precedence).</summary>
    public static IConfiguration BuildConfiguration(string[] args, string? apiProjectDirectory) =>
        BuildConfiguration(args, apiProjectDirectory, typeof(DentalLabDbContextFactory).Assembly);

    /// <summary>
    /// As <see cref="BuildConfiguration(string[], string?)"/>, reading the user-secrets store named by the
    /// <c>UserSecretsId</c> of <paramref name="userSecretsAssembly"/> (none if it has no such attribute).
    /// Tests pass their own assembly so a developer's real secrets are never read.
    /// </summary>
    public static IConfiguration BuildConfiguration(string[] args, string? apiProjectDirectory, Assembly userSecretsAssembly)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(userSecretsAssembly);

        var environmentName = ResolveEnvironmentName(args, Environment.GetEnvironmentVariable);
        var isDevelopment = string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase);
        var builder = new ConfigurationBuilder();

        if (apiProjectDirectory is not null)
        {
            builder.SetBasePath(apiProjectDirectory)
                .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                .AddJsonFile($"appsettings.{environmentName}.json", optional: true, reloadOnChange: false);
        }

        if (isDevelopment)
        {
            // The API's own user-secrets store (UserSecretsId of the API assembly).
            builder.AddUserSecrets(userSecretsAssembly, optional: true, reloadOnChange: false);
        }

        builder.AddEnvironmentVariables().AddCommandLine(args);

        if (apiProjectDirectory is not null)
        {
            builder.AddDentalLabLocalSettings(environmentName, apiProjectDirectory);
        }

        return builder.Build();
    }

    /// <summary><c>--environment</c> argument, then ASPNETCORE_ENVIRONMENT, then DOTNET_ENVIRONMENT, then Development.</summary>
    public static string ResolveEnvironmentName(string[] args, Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var fromArguments = new ConfigurationBuilder().AddCommandLine(args).Build()["environment"];
        return new[] { fromArguments, getEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), getEnvironmentVariable("DOTNET_ENVIRONMENT") }
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?? Environments.Development;
    }

    /// <summary>
    /// The API project folder (the one containing <c>DentalLab.Api.csproj</c>), searched upwards from
    /// each start folder; also matches <c>src/DentalLab.Api</c> or <c>DentalLab.Api</c> below a parent.
    /// Returns <c>null</c> when not found (for example when the migration bundle runs on a server).
    /// </summary>
    public static string? FindApiProjectDirectory(params string[] startDirectories)
    {
        ArgumentNullException.ThrowIfNull(startDirectories);

        foreach (var start in startDirectories.Where(directory => !string.IsNullOrWhiteSpace(directory)))
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                foreach (var candidate in new[]
                {
                    directory.FullName,
                    Path.Combine(directory.FullName, ApiProjectName),
                    Path.Combine(directory.FullName, "src", ApiProjectName),
                })
                {
                    if (File.Exists(Path.Combine(candidate, ApiProjectName + ".csproj")))
                    {
                        return candidate;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Turns "connection string not initialized" into an actionable message, without details.</summary>
    private sealed class MissingConnectionStringGuard : DbConnectionInterceptor
    {
        public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            EnsureConfigured(connection);
            return result;
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            EnsureConfigured(connection);
            return ValueTask.FromResult(result);
        }

        private static void EnsureConfigured(DbConnection connection)
        {
            if (string.IsNullOrWhiteSpace(connection.ConnectionString))
            {
                throw new InvalidOperationException(MissingConnectionStringMessage);
            }
        }
    }

    /// <summary>Shown when a design-time command needs a database but no connection string is configured.</summary>
    public const string MissingConnectionStringMessage =
        "No database connection string for this EF Core command. Set 'ConnectionStrings:DentalLab' in "
        + "src/DentalLab.Api/" + LocalSettingsConfiguration.FileName + " (copy " + LocalSettingsConfiguration.ExampleFileName
        + "), in the API's user-secrets or in the ConnectionStrings__DentalLab environment variable, or pass --connection "
        + "(dotnet ef database update, dotnet ef migrations list, or the migration bundle). "
        + "Local settings and user-secrets are read only in the Development environment (the default for dotnet ef).";
}
