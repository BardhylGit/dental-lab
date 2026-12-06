namespace DentalLab.Api.Configuration;

/// <summary>Reads the application's database connection string (D028, D029).</summary>
public static class DatabaseConfiguration
{
    /// <summary>Connection string name, i.e. configuration key <c>ConnectionStrings:DentalLab</c>.</summary>
    public const string ConnectionStringName = DentalLab.Infrastructure.Persistence.PersistenceServiceCollectionExtensions.ConnectionStringName;

    /// <summary>
    /// Returns the connection string of the application user <c>dentallab</c>. It comes from the
    /// git-ignored <c>appsettings.Local.json</c> or <c>dotnet user-secrets</c> in Development and from
    /// the external secrets file in production, never from committed appsettings files.
    /// </summary>
    /// <exception cref="InvalidOperationException">No connection string is configured.</exception>
    public static string GetRequiredConnectionString(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // The message names the key only; it never contains connection details.
            throw new InvalidOperationException(
                $"'ConnectionStrings:{ConnectionStringName}' is not configured. In Development use '{LocalSettingsConfiguration.FileName}' "
                + $"(copy '{LocalSettingsConfiguration.ExampleFileName}') or 'dotnet user-secrets'; in production use the external "
                + $"secrets file ({DataRootConfiguration.SecretsFileName}).");
        }

        return connectionString;
    }
}
