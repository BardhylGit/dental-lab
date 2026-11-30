namespace DentalLab.Api.Configuration;

/// <summary>
/// CORS for the separate frontend origin (ADR 0003, D028): an explicit allow-list from
/// <c>Cors:AllowedOrigins</c>, credentials allowed, and only the needed methods and headers.
/// A wildcard is rejected in every environment; in Production the list must not be empty and
/// every origin must use HTTPS.
/// </summary>
public static class CorsConfiguration
{
    public const string PolicyName = "DentalLabFrontend";
    public const string AllowedOriginsKey = "Cors:AllowedOrigins";

    public static readonly IReadOnlyList<string> AllowedMethods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    public static readonly IReadOnlyList<string> AllowedHeaders = ["Content-Type", "X-XSRF-TOKEN", "Idempotency-Key", "X-Correlation-ID"];

    public static readonly IReadOnlyList<string> ExposedHeaders = ["X-Correlation-ID", "Content-Disposition"];

    public static IServiceCollection AddDentalLabCors(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);

        var origins = GetValidatedOrigins(configuration, environment);
        services.AddCors(options => options.AddPolicy(PolicyName, policy =>
        {
            if (origins.Count == 0)
            {
                return; // No origin is allowed.
            }

            policy.WithOrigins([.. origins])
                .AllowCredentials()
                .WithMethods([.. AllowedMethods])
                .WithHeaders([.. AllowedHeaders])
                .WithExposedHeaders([.. ExposedHeaders])
                .SetPreflightMaxAge(TimeSpan.FromMinutes(10));
        }));

        return services;
    }

    /// <summary>Reads and validates the allowed origins, normalized to <c>scheme://host[:port]</c>.</summary>
    /// <exception cref="InvalidOperationException">The configuration breaks the CORS rules.</exception>
    public static IReadOnlyList<string> GetValidatedOrigins(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var configured = configuration.GetSection(AllowedOriginsKey).Get<string[]>() ?? [];
        var origins = new List<string>();

        foreach (var entry in configured.Select(value => value?.Trim()).Where(value => !string.IsNullOrEmpty(value)))
        {
            if (entry!.Contains('*', StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"'{AllowedOriginsKey}' must not contain wildcards; list each trusted origin explicitly.");
            }

            if (!Uri.TryCreate(entry, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                || uri.PathAndQuery != "/"
                || !string.IsNullOrEmpty(uri.Fragment)
                || !string.IsNullOrEmpty(uri.UserInfo))
            {
                throw new InvalidOperationException($"'{AllowedOriginsKey}' contains an invalid origin '{entry}'; use scheme://host[:port].");
            }

            if (environment.IsProduction() && uri.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException($"'{AllowedOriginsKey}' must use HTTPS origins in Production ('{entry}').");
            }

            origins.Add(uri.GetLeftPart(UriPartial.Authority));
        }

        if (environment.IsProduction() && origins.Count == 0)
        {
            throw new InvalidOperationException($"'{AllowedOriginsKey}' must list the frontend origin(s) in Production.");
        }

        return origins.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
