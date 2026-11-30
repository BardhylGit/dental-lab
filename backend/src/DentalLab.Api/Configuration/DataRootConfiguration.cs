namespace DentalLab.Api.Configuration;

/// <summary>
/// Resolves the configurable data root and loads the optional external secrets file
/// <c>{DataRoot}/config/appsettings.Secrets.json</c> (D028).
/// </summary>
/// <remarks>
/// The data root holds persistent data (secrets file, keys, files, logs) outside the deployment
/// directory, so it is never hard-coded and no drive letter is assumed. Outside Development it
/// must be an absolute path that is not inside the application's content root, because a
/// deployment replaces the whole application directory.
/// </remarks>
public static class DataRootConfiguration
{
    /// <summary>Configuration key of the data root (environment variable <c>Storage__DataRoot</c>).</summary>
    public const string DataRootKey = "Storage:DataRoot";

    /// <summary>File name of the external secrets file inside <c>{DataRoot}/config</c>.</summary>
    public const string SecretsFileName = "appsettings.Secrets.json";

    /// <summary>
    /// Adds the external secrets file as an optional JSON configuration source when a data root is configured.
    /// </summary>
    public static IConfigurationBuilder AddDentalLabSecretsFile(
        this IConfigurationManager configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var dataRoot = ResolveDataRoot(configuration, environment);
        if (dataRoot is null)
        {
            return configuration;
        }

        var secretsFile = Path.Combine(dataRoot, "config", SecretsFileName);
        return configuration.AddJsonFile(secretsFile, optional: true, reloadOnChange: false);
    }

    /// <summary>
    /// Returns the full data root path, or <c>null</c> in Development when none is configured.
    /// </summary>
    /// <exception cref="InvalidOperationException">The data root is missing or invalid outside Development.</exception>
    public static string? ResolveDataRoot(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var configured = configuration[DataRootKey];
        var isDevelopment = environment.IsDevelopment();

        if (string.IsNullOrWhiteSpace(configured))
        {
            return isDevelopment
                ? null
                : throw new InvalidOperationException(
                    $"'{DataRootKey}' must be configured outside Development (for example with the environment variable 'Storage__DataRoot').");
        }

        if (isDevelopment)
        {
            // Relative paths are allowed in Development and resolve against the content root.
            return Path.GetFullPath(configured, environment.ContentRootPath);
        }

        if (!Path.IsPathFullyQualified(configured))
        {
            throw new InvalidOperationException($"'{DataRootKey}' must be an absolute path outside Development.");
        }

        var dataRoot = Path.GetFullPath(configured);
        if (IsSameOrInside(dataRoot, environment.ContentRootPath))
        {
            throw new InvalidOperationException(
                $"'{DataRootKey}' must not be inside the application directory, because deployments replace that directory.");
        }

        return dataRoot;
    }

    private static bool IsSameOrInside(string path, string directory)
    {
        var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        var normalizedDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(normalizedDirectory, StringComparison.OrdinalIgnoreCase);
    }
}
