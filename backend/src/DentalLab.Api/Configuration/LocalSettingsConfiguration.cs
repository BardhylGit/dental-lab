using Microsoft.Extensions.Configuration.CommandLine;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace DentalLab.Api.Configuration;

/// <summary>
/// The optional, developer-specific <c>appsettings.Local.json</c> (D028, approved 2026-12-06).
/// It is loaded only in the Development environment, never in any other, and is git-ignored and
/// never published. Used by both the API host and the design-time DbContext factory, so both have
/// the same precedence:
/// <c>appsettings.json</c> &lt; <c>appsettings.Development.json</c> &lt; user-secrets &lt;
/// <c>appsettings.Local.json</c> &lt; environment variables &lt; command line.
/// </summary>
public static class LocalSettingsConfiguration
{
    public const string FileName = "appsettings.Local.json";

    /// <summary>The tracked template developers copy to <see cref="FileName"/>.</summary>
    public const string ExampleFileName = "appsettings.Local.example.json";

    /// <summary>
    /// In Development only, inserts <see cref="FileName"/> from <paramref name="contentRootPath"/>
    /// as an optional source right before the unprefixed environment variables (or the command
    /// line), so it overrides the appsettings files and user-secrets while environment variables
    /// and command-line arguments still override it.
    /// </summary>
    public static IConfigurationBuilder AddDentalLabLocalSettings(
        this IConfigurationBuilder configuration,
        string environmentName,
        string contentRootPath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRootPath);

        if (!string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase))
        {
            return configuration;
        }

        var source = new JsonConfigurationSource
        {
            Path = Path.Combine(contentRootPath, FileName),
            Optional = true,
            ReloadOnChange = false,
        };
        source.ResolveFileProvider();

        configuration.Sources.Insert(InsertionIndex(configuration.Sources), source);
        return configuration;
    }

    private static int InsertionIndex(IList<IConfigurationSource> sources)
    {
        for (var index = sources.Count - 1; index >= 0; index--)
        {
            // The host's unprefixed environment variables (prefixed ones such as ASPNETCORE_ come first and only
            // carry host settings).
            if (sources[index] is EnvironmentVariablesConfigurationSource { Prefix: null or "" })
            {
                return index;
            }
        }

        // The last command-line source: WebApplicationBuilder also adds an early one for host settings.
        for (var index = sources.Count - 1; index >= 0; index--)
        {
            if (sources[index] is CommandLineConfigurationSource)
            {
                return index;
            }
        }

        return sources.Count;
    }
}
