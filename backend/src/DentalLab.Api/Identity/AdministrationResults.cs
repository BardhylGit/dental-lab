using DentalLab.Application.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace DentalLab.Api.Identity;

/// <summary>Maps a failed <see cref="AdministrationResult{T}"/> to the standard ProblemDetails response.</summary>
internal static class AdministrationResults
{
    public static ObjectResult Problem(ControllerBase controller, ProblemDetailsFactory factory, AdministrationError error)
    {
        var context = controller.HttpContext;
        if (error.Kind == AdministrationFailure.Invalid)
        {
            var errors = new ModelStateDictionary();
            errors.AddModelError(error.Field ?? string.Empty, error.Message ?? "Invalid value.");
            var validation = factory.CreateValidationProblemDetails(context, errors, StatusCodes.Status400BadRequest);
            return new ObjectResult(validation) { StatusCode = StatusCodes.Status400BadRequest };
        }

        var status = error.Kind switch
        {
            AdministrationFailure.NotFound => StatusCodes.Status404NotFound,
            AdministrationFailure.Forbidden => StatusCodes.Status403Forbidden,
            _ => StatusCodes.Status409Conflict,
        };
        var problem = factory.CreateProblemDetails(context, status);
        problem.Extensions["code"] = error.Code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
