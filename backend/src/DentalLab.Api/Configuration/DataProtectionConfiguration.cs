using Microsoft.AspNetCore.DataProtection;

namespace DentalLab.Api.Configuration;

/// <summary>
/// ASP.NET Core Data Protection with the approved settings (D028): keys persist in
/// <c>{DataRoot}/keys</c>, outside the deployment directory (the data root is validated to lie
/// outside it), under the fixed application name <c>DentalLab</c>. Standard lifetime and rotation;
/// no DPAPI or custom key encryption. Keys are unencrypted at rest and protected by NTFS
/// permissions on the server (accepted in D028). Cookies and antiforgery tokens therefore survive
/// restarts, app-pool recycles and redeployments.
/// </summary>
public static class DataProtectionConfiguration
{
    public const string ApplicationName = "DentalLab";
    public const string KeysDirectoryName = "keys";

    public static IServiceCollection AddDentalLabDataProtection(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);

        var builder = services.AddDataProtection().SetApplicationName(ApplicationName);

        var keysDirectory = GetKeysDirectory(configuration, environment);
        if (keysDirectory is not null)
        {
            builder.PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
        }

        return services;
    }

    /// <summary>
    /// <c>{DataRoot}/keys</c>; <c>null</c> only in Development without a data root, where the
    /// framework's default key location is used.
    /// </summary>
    public static string? GetKeysDirectory(IConfiguration configuration, IHostEnvironment environment)
    {
        var dataRoot = DataRootConfiguration.ResolveDataRoot(configuration, environment);
        return dataRoot is null ? null : Path.Combine(dataRoot, KeysDirectoryName);
    }
}
