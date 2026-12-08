using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Identity;

/// <summary>
/// User (employee) management (T07, D003): requires <c>Users.Manage</c>. Responses never contain
/// password hashes, security stamps or tokens. Create, update and password reset follow the
/// permission-subset rule: 403 <c>permission_delegation_forbidden</c> when the user's current or
/// requested role grants a permission the caller doesn't hold.
/// </summary>
[ApiController]
[Route("api/users")]
[RequirePermission(Permissions.UsersManage)]
public sealed class UsersController(UserAdministrationService users, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>Users ordered by full name, filtered server-side (<c>search</c>, <c>isActive</c>) and paged.</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<UserSummaryResponse>>> List([FromQuery] PageRequest paging, [FromQuery] UserListFilter filter, CancellationToken cancellationToken) =>
        Ok(await users.ListAsync(paging, filter, cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<UserResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await users.GetAsync(id, cancellationToken);
        return result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Creates an active user with one role. With <c>canLogin</c> the initial password must be
    /// changed at first sign-in; without it the employee has no password and can't sign in.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<UserResponse>> Create(CreateUserRequest request, CancellationToken cancellationToken)
    {
        var result = await users.CreateAsync(CurrentUserAccess.RequiredUserId(HttpContext), request, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Updates name, email, role, <c>isActive</c> and <c>canLogin</c>. A role change, deactivation or
    /// revoked application access ends the user's sessions. 409 <c>last_administrator</c> when no
    /// eligible administrator would remain; 409 <c>concurrency_conflict</c> for a stale <c>version</c>.
    /// </summary>
    [HttpPut("{id:guid}")]
    public async Task<ActionResult<UserResponse>> Update(Guid id, UpdateUserRequest request, CancellationToken cancellationToken)
    {
        var result = await users.UpdateAsync(CurrentUserAccess.RequiredUserId(HttpContext), id, request, cancellationToken);
        return result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Sets a new password; the user must change it at next sign-in and all sessions end.</summary>
    [HttpPost("{id:guid}/reset-password")]
    public async Task<IActionResult> ResetPassword(Guid id, ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await users.ResetPasswordAsync(CurrentUserAccess.RequiredUserId(HttpContext), id, request, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }
}
