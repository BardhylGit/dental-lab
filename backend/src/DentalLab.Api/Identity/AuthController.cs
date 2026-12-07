using DentalLab.Api.ErrorHandling;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace DentalLab.Api.Identity;

/// <summary>
/// Login, logout, the current user and password change (T06). State-changing calls require the
/// antiforgery token. The current user includes the role and its permissions, read from the
/// database on each request (T07).
/// </summary>
[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    IUserAccessReader accessReader,
    ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>
    /// Signs in with user name and password (browser-session cookie). Every failure, including an
    /// unknown user, an inactive or login-disabled user and a locked-out account, returns the same
    /// 401 <c>invalid_credentials</c> (approved 2026-12-03).
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<ActionResult<CurrentUserResponse>> Login(LoginRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await signInManager.PasswordSignInAsync(request.UserName, request.Password, isPersistent: false, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            return Problem(StatusCodes.Status401Unauthorized, ErrorCodes.InvalidCredentials);
        }

        var user = await userManager.FindByNameAsync(request.UserName);
        var access = user is null ? null : await accessReader.FindAsync(user.Id, HttpContext.RequestAborted);
        return access is null ? Problem(StatusCodes.Status401Unauthorized, ErrorCodes.InvalidCredentials) : CurrentUserResponse.From(access);
    }

    /// <summary>Ends the session. Idempotent: also succeeds when not signed in.</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        return NoContent();
    }

    /// <summary>
    /// The signed-in user with role and permissions; 401 when there is no valid session. Allowed
    /// while a password change is pending.
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    [AllowWhilePasswordChangeRequired]
    public ActionResult<CurrentUserResponse> Me()
    {
        var access = CurrentUserAccess.Get(HttpContext);
        return access is null ? Problem(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized) : CurrentUserResponse.From(access);
    }

    /// <summary>
    /// Changes the signed-in user's password and clears <c>mustChangePassword</c>. The session
    /// continues; other sessions of the user end (new security stamp).
    /// </summary>
    [HttpPost("change-password")]
    [Authorize]
    [AllowWhilePasswordChangeRequired]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return Problem(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized);
        }

        var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            var errors = new ModelStateDictionary();
            foreach (var error in result.Errors)
            {
                var field = error.Code == nameof(IdentityErrorDescriber.PasswordMismatch) ? "currentPassword" : "newPassword";
                errors.AddModelError(field, error.Description);
            }

            var problem = problemDetailsFactory.CreateValidationProblemDetails(HttpContext, errors, StatusCodes.Status400BadRequest);
            return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
        }

        if (user.MustChangePassword)
        {
            user.MustChangePassword = false;
            await userManager.UpdateAsync(user);
        }

        await signInManager.RefreshSignInAsync(user);
        return NoContent();
    }

    private ObjectResult Problem(int status, string code)
    {
        var problem = problemDetailsFactory.CreateProblemDetails(HttpContext, status);
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
