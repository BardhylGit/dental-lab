namespace DentalLab.Api.Configuration;

/// <summary>
/// Response headers for every API response (T32), including ProblemDetails written by the exception
/// handler and status-code pages (set when the response starts, so clearing the response can't drop them).
/// The API only returns JSON and file downloads, so nothing it sends may be rendered, framed or sniffed:
/// <list type="bullet">
/// <item><c>X-Content-Type-Options: nosniff</c>, <c>X-Frame-Options: DENY</c>, <c>Referrer-Policy: no-referrer</c>;</item>
/// <item>a deny-all <c>Content-Security-Policy</c> with <c>sandbox</c> (documents opened directly never run script);</item>
/// <item><c>Cache-Control: no-store</c> unless the endpoint set its own (prices, balances and patient
/// references are never kept in a shared workstation's browser cache).</item>
/// </list>
/// HSTS is added outside Development by the standard middleware (<see cref="AddDentalLabHsts"/>).
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public const string ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; sandbox";

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            if (string.IsNullOrEmpty(headers.CacheControl))
            {
                headers.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });

        await next(context);
    }
}

public static class SecurityHeadersConfiguration
{
    /// <summary>A modest HSTS lifetime (ADR 0001/0003: private CA on a LAN), without subdomains or preload.</summary>
    public static readonly TimeSpan HstsMaxAge = TimeSpan.FromDays(30);

    public static IServiceCollection AddDentalLabHsts(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.AddHsts(options =>
        {
            options.MaxAge = HstsMaxAge;
            options.IncludeSubDomains = false;
            options.Preload = false;
        });
    }

    /// <summary>Security headers on every response; HSTS (HTTPS requests only) outside Development.</summary>
    public static WebApplication UseDentalLabSecurityHeaders(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<SecurityHeadersMiddleware>();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        return app;
    }
}
