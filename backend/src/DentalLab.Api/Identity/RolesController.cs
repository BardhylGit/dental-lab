using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Identity;

/// <summary>
/// Role management (T07, D026). Requires <c>Roles.Manage</c>; listing roles is also allowed with
/// <c>Users.Manage</c>, because assigning a role to a user needs the list. Each action declares its
/// permission (a class-level policy would be combined with the action's, not replaced).
/// Changes follow the permission-subset rule: 403 <c>permission_delegation_forbidden</c> when the
/// role's current or requested permissions include one the caller doesn't hold.
/// </summary>
[ApiController]
[Route("api/roles")]
public sealed class RolesController(RoleAdministrationService roles, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    [HttpGet]
    [RequirePermission(Permissions.RolesManage, Permissions.UsersManage)]
    public async Task<ActionResult<IReadOnlyList<RoleSummaryResponse>>> List(CancellationToken cancellationToken) =>
        Ok(await roles.ListAsync(cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.RolesManage)]
    public async Task<ActionResult<RoleResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await roles.GetAsync(id, cancellationToken);
        return result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Creates a role. 409 <c>role_name_taken</c> when the name exists (ignoring case).</summary>
    [HttpPost]
    [RequirePermission(Permissions.RolesManage)]
    public async Task<ActionResult<RoleResponse>> Create(CreateRoleRequest request, CancellationToken cancellationToken)
    {
        var result = await roles.CreateAsync(CurrentUserAccess.RequiredUserId(HttpContext), request, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Replaces the name, description and permission set. 409 <c>concurrency_conflict</c> for a stale
    /// <c>version</c>; 409 <c>last_administrator</c> when no eligible administrator would remain.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.RolesManage)]
    public async Task<ActionResult<RoleResponse>> Update(Guid id, UpdateRoleRequest request, CancellationToken cancellationToken)
    {
        var result = await roles.UpdateAsync(CurrentUserAccess.RequiredUserId(HttpContext), id, request, cancellationToken);
        return result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Deletes a role without users; 409 <c>role_in_use</c> otherwise.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.RolesManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await roles.DeleteAsync(CurrentUserAccess.RequiredUserId(HttpContext), id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }
}

/// <summary>The fixed permission catalog (D026), for the role editor.</summary>
[ApiController]
[Route("api/permissions")]
public sealed class PermissionsController : ControllerBase
{
    [HttpGet]
    [RequirePermission(Permissions.RolesManage)]
    public ActionResult<IReadOnlyList<PermissionResponse>> List() => Ok(RoleAdministrationService.Catalog());
}
