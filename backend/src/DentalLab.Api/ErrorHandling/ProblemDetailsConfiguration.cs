using DentalLab.Api.Logging;
using Microsoft.AspNetCore.Mvc;

namespace DentalLab.Api.ErrorHandling;

/// <summary>
/// One ProblemDetails shape for every error (RFC 9457): MVC results (400/401/403/404/409...),
/// status-code pages (unknown routes, 405) and unhandled exceptions all carry a stable
/// <c>code</c> and the request's <c>correlationId</c>.
/// </summary>
public static class ProblemDetailsConfiguration
{
    public static IServiceCollection AddDentalLabProblemDetails(this IServiceCollection services)
    {
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            var isValidationProblem = problem is ValidationProblemDetails or HttpValidationProblemDetails;

            problem.Extensions.TryAdd("code", ErrorCodes.ForStatus(problem.Status, isValidationProblem));
            problem.Extensions["correlationId"] = CorrelationIdMiddleware.Get(context.HttpContext);
            problem.Instance ??= context.HttpContext.Request.Path;
        });
        services.AddExceptionHandler<GlobalExceptionHandler>();
        return services;
    }
}
