using System.Security.Claims;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DentalLab.Api.Identity;

/// <summary>
/// Cookie authentication for the REST API (ADR 0003, T06): ASP.NET Core Identity's application
/// cookie, host-only on the API, HttpOnly, Secure, SameSite=Strict. A browser-session cookie with a
/// sliding idle timeout and an absolute lifetime. REST semantics: 401/403, never a redirect.
/// From T07, every request with a session cookie re-reads the account from the database
/// (<see cref="IUserAccessReader"/>): a missing, inactive or login-disabled user, or a changed
/// security stamp, ends the session at once (401, cookie removed).
/// </summary>
public static class AuthenticationConfiguration
{
    /// <summary>
    /// The <c>__Host-</c> prefix makes browsers enforce what ADR 0003 requires: Secure, Path=/ and
    /// no Domain attribute (host-only on the API host).
    /// </summary>
    public const string CookieName = "__Host-DentalLab.Auth";

    /// <summary>Signed out after this much inactivity (approved 2026-12-03).</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(60);

    /// <summary>Signed out this long after sign-in, even when active (approved 2026-12-03).</summary>
    public static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromHours(12);

    /// <summary>Authentication property recording when the session started; survives sliding renewal.</summary>
    internal const string SignedInAtItem = ".dentallab.signed-in-at";

    public static IServiceCollection AddDentalLabAuthentication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddDentalLabIdentity().AddSignInManager();

        services
            .AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, options =>
            {
                options.Cookie.Name = CookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.Path = "/";
                options.Cookie.Domain = null;
                options.Cookie.IsEssential = true;

                options.ExpireTimeSpan = IdleTimeout;
                options.SlidingExpiration = true;

                options.Events = new CookieAuthenticationEvents
                {
                    // REST API: answer with a status code; status-code pages turn it into ProblemDetails.
                    OnRedirectToLogin = context => SetStatus(context.HttpContext, StatusCodes.Status401Unauthorized),
                    OnRedirectToAccessDenied = context => SetStatus(context.HttpContext, StatusCodes.Status403Forbidden),
                    OnRedirectToLogout = context => SetStatus(context.HttpContext, StatusCodes.Status204NoContent),
                    OnRedirectToReturnUrl = context => SetStatus(context.HttpContext, StatusCodes.Status204NoContent),
                    OnSigningIn = RecordSessionStart,
                    OnValidatePrincipal = ValidateSessionAsync,
                };
            });

        // Cookie expiry and the absolute lifetime use the application's clock.
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<TimeProvider>((options, clock) => options.TimeProvider = clock);

        services.AddDentalLabAuthorization();
        return services;
    }

    private static Task SetStatus(HttpContext context, int statusCode)
    {
        context.Response.StatusCode = statusCode;
        return Task.CompletedTask;
    }

    private static Task RecordSessionStart(CookieSigningInContext context)
    {
        // Only on a real sign-in: sliding renewals keep the original start time.
        if (!context.Properties.Items.ContainsKey(SignedInAtItem))
        {
            var now = context.Options.TimeProvider?.GetUtcNow() ?? DateTimeOffset.UtcNow;
            context.Properties.Items[SignedInAtItem] = now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return Task.CompletedTask;
    }

    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var now = context.Options.TimeProvider?.GetUtcNow() ?? DateTimeOffset.UtcNow;
        if (!context.Properties.Items.TryGetValue(SignedInAtItem, out var value)
            || !long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            || now - DateTimeOffset.FromUnixTimeSeconds(seconds) >= AbsoluteLifetime)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }

        // T07: the account is checked against the database on every request (D026), not periodically.
        var access = await LoadValidAccessAsync(context);
        if (access is null)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }

        CurrentUserAccess.Set(context.HttpContext, access);
    }

    /// <summary>
    /// The user's current access, or null when the session must end: the user no longer exists, is
    /// inactive, has lost application access (<c>CanLogin</c>), or the security stamp changed
    /// (password change or reset, role change, deactivation).
    /// </summary>
    private static async Task<UserAccess?> LoadValidAccessAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        if (principal is null)
        {
            return null;
        }

        var services = context.HttpContext.RequestServices;
        var claimTypes = services.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity;
        if (!Guid.TryParse(principal.FindFirstValue(claimTypes.UserIdClaimType), out var userId))
        {
            return null;
        }

        var access = await services.GetRequiredService<IUserAccessReader>().FindAsync(userId, context.HttpContext.RequestAborted);
        if (access is null || !access.CanUseSession)
        {
            return null;
        }

        var stamp = principal.FindFirstValue(claimTypes.SecurityStampClaimType);
        return string.Equals(stamp, access.SecurityStamp, StringComparison.Ordinal) ? access : null;
    }
}
