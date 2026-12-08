using DentalLab.Api.ErrorHandling;
using DentalLab.Application.Audit;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Audit;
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
public sealed partial class AuthController(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    IUserAccessReader accessReader,
    AuditLog audit,
    ILogger<AuthController> logger,
    ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning, Message = "The sign-out was completed but its audit entry could not be saved.")]
    private static partial void LogLogoutAuditFailed(ILogger logger, Exception exception);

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
        var user = await userManager.FindByNameAsync(request.UserName);
        if (!result.Succeeded)
        {
            await AuditLoginFailureAsync(user, result);
            return Problem(StatusCodes.Status401Unauthorized, ErrorCodes.InvalidCredentials);
        }

        var access = user is null ? null : await accessReader.FindAsync(user.Id, HttpContext.RequestAborted);
        if (access is null)
        {
            return Problem(StatusCodes.Status401Unauthorized, ErrorCodes.InvalidCredentials);
        }

        audit.Add(AuditActions.LoginSucceeded, AuditEntityTypes.User, access.UserId.ToString(), actorUserId: access.UserId, actorUserName: access.UserName);
        await audit.SaveAsync(HttpContext.RequestAborted);
        return CurrentUserResponse.From(access);
    }

    /// <summary>
    /// Records a failed sign-in (T09). For an existing account the entry names the account and the
    /// reason; for an unknown user name nothing identifying is stored, because the typed text may be
    /// a mistyped password. The response stays the generic 401 either way.
    /// </summary>
    private async Task AuditLoginFailureAsync(ApplicationUser? user, Microsoft.AspNetCore.Identity.SignInResult result)
    {
        var reason = user is null ? "unknown_user"
            : result.IsLockedOut ? "locked_out"
            : result.IsNotAllowed ? "not_allowed"
            : "invalid_credentials";
        audit.Add(AuditActions.LoginFailed, AuditEntityTypes.User, user?.Id.ToString(), new Dictionary<string, object?> { ["reason"] = reason });
        await audit.SaveAsync(HttpContext.RequestAborted);
    }

    /// <summary>Ends the session. Idempotent: also succeeds when not signed in.</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout()
    {
        // Ending the session never depends on the audit write: sign out first, then record it.
        var access = CurrentUserAccess.Get(HttpContext);
        await HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        if (access is not null)
        {
            try
            {
                audit.Add(AuditActions.Logout, AuditEntityTypes.User, access.UserId.ToString());
                await audit.SaveAsync(HttpContext.RequestAborted);
            }
            catch (Exception exception) when (exception is Microsoft.EntityFrameworkCore.DbUpdateException or System.Data.Common.DbException or InvalidOperationException)
            {
                LogLogoutAuditFailed(logger, exception);
            }
        }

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

        // The flag and the audit entry (which records only that the password changed, never a
        // password or hash) are saved by the same SaveChanges as the new password hash.
        var mustChangePassword = user.MustChangePassword;
        user.MustChangePassword = false;
        var entry = audit.Add(AuditActions.PasswordChanged, AuditEntityTypes.User, user.Id.ToString());

        var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            user.MustChangePassword = mustChangePassword;
            audit.Discard(entry);

            var errors = new ModelStateDictionary();
            foreach (var error in result.Errors)
            {
                var field = error.Code == nameof(IdentityErrorDescriber.PasswordMismatch) ? "currentPassword" : "newPassword";
                errors.AddModelError(field, error.Description);
            }

            var problem = problemDetailsFactory.CreateValidationProblemDetails(HttpContext, errors, StatusCodes.Status400BadRequest);
            return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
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
