using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Api.ErrorHandling;

/// <summary>
/// Turns unhandled exceptions into ProblemDetails. Responses never contain exception messages,
/// stack traces or other internal details in any environment. The full exception is logged once, at
/// Error, by ASP.NET Core's exception handler middleware, with the request's correlation id.
/// </summary>
internal sealed class GlobalExceptionHandler(IProblemDetailsService problemDetailsService) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, code) = exception switch
        {
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, ErrorCodes.ConcurrencyConflict),
            BadHttpRequestException badRequest => (badRequest.StatusCode, ErrorCodes.ForStatus(badRequest.StatusCode, isValidationProblem: false)),
            _ => (StatusCodes.Status500InternalServerError, ErrorCodes.InternalError),
        };

        httpContext.Response.StatusCode = status;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Extensions = { ["code"] = code },
            },
        });
    }
}
