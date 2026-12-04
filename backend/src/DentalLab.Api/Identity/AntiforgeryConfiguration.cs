using DentalLab.Api.ErrorHandling;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Identity;

/// <summary>
/// ASP.NET Core's built-in antiforgery for the cross-origin SPA (ADR 0003): the request token is
/// fetched from <c>GET /api/antiforgery/token</c> and sent in <c>X-XSRF-TOKEN</c>; the cookie token
/// is HttpOnly, Secure, SameSite=Strict and host-only. Every POST/PUT/PATCH/DELETE on a controller
/// is validated by <see cref="IAntiforgery.ValidateRequestAsync"/>; failures return a 400
/// ProblemDetails with code <c>antiforgery_validation_failed</c>.
/// </summary>
public static class AntiforgeryConfiguration
{
    public const string HeaderName = "X-XSRF-TOKEN";
    public const string CookieName = "__Host-DentalLab.Antiforgery";

    public static IServiceCollection AddDentalLabAntiforgery(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddAntiforgery(options =>
        {
            options.HeaderName = HeaderName;
            options.Cookie.Name = CookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
            options.Cookie.Domain = null;
            options.Cookie.IsEssential = true;
        });
        return services;
    }

    /// <summary>Validates every state-changing controller request.</summary>
    public static void AddDentalLabAntiforgeryFilters(this MvcOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Filters.Add<AntiforgeryValidationFilter>();
    }
}

/// <summary>
/// The REST equivalent of MVC's <c>AutoValidateAntiforgeryToken</c> (which needs MVC view services):
/// validates unsafe methods with the framework's <see cref="IAntiforgery"/>; safe methods and
/// actions marked <see cref="IgnoreAntiforgeryTokenAttribute"/> are skipped. It runs after
/// <c>[Authorize]</c>, so an unauthenticated request still gets 401.
/// </summary>
internal sealed class AntiforgeryValidationFilter(IAntiforgery antiforgery, ProblemDetailsFactory problemDetailsFactory)
    : IAsyncAuthorizationFilter, IOrderedFilter
{
    // Same order as the framework's antiforgery filter: after authorization filters (order 0).
    public int Order => 1000;

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method))
        {
            return;
        }

        if (context.ActionDescriptor.EndpointMetadata.OfType<IgnoreAntiforgeryTokenAttribute>().Any())
        {
            return;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            var problem = problemDetailsFactory.CreateProblemDetails(context.HttpContext, StatusCodes.Status400BadRequest);
            problem.Extensions["code"] = ErrorCodes.AntiforgeryValidationFailed;
            context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
        }
    }
}
