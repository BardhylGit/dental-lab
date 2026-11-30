namespace DentalLab.Api.Configuration;

/// <summary>Reads the application's database connection string (D028, D029).</summary>
public static class DatabaseConfiguration
{
    /// <summary>Connection string name, i.e. configuration key <c>ConnectionStrings:DentalLab</c>.</summary>
    public const string ConnectionStringName = "DentalLab";

    /// <summary>
    /// Returns the connection string of the application user <c>dentallab</c>. It comes from
    /// <c>dotnet user-secrets</c> in Development and from the external secrets file in production,
    /// never from committed appsettings files.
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
                $"'ConnectionStrings:{ConnectionStringName}' is not configured. Use 'dotnet user-secrets' in Development "
                + $"or the external secrets file ({DataRootConfiguration.SecretsFileName}) in production.");
        }

        return connectionString;
    }
}
