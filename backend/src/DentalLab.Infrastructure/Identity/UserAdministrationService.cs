using DentalLab.Application.Audit;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// User (employee) management (T07, D003): list, read, create, update, activate/deactivate, grant
/// or revoke application access (<c>CanLogin</c>), assign the single role and reset a password.
/// ASP.NET Core Identity enforces the T06 user-name and password policy.
/// </summary>
/// <remarks>
/// Session invalidation: a role change, deactivation, revoking application access and a password
/// reset renew the user's security stamp. The stamp is compared on every request, so all of the
/// user's existing sessions end at their next request (401). Changes that could leave no eligible
/// administrator are rolled back (<see cref="AdministratorInvariant"/>).
/// </remarks>
public sealed class UserAdministrationService(DentalLabDbContext db, UserManager<ApplicationUser> userManager, AuditLog audit)
{
    public async Task<PagedResult<UserSummaryResponse>> ListAsync(PageRequest paging, UserListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Users.AsNoTracking();
        if (filter.IsActive is { } isActive)
        {
            query = query.Where(user => user.IsActive == isActive);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(user => EF.Functions.ILike(user.UserName!, pattern, @"\") || EF.Functions.ILike(user.FullName, pattern, @"\"));
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(user => user.FullName)
            .ThenBy(user => user.UserName)
            .ThenBy(user => user.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(user => new UserSummaryResponse(
                user.Id,
                user.UserName ?? string.Empty,
                user.FullName,
                user.Email,
                new RoleReference(user.RoleId, user.Role!.Name),
                user.IsActive,
                user.CanLogin,
                user.MustChangePassword))
            .ToListAsync(cancellationToken);

        return new PagedResult<UserSummaryResponse>(items, paging.Page, paging.PageSize, total);
    }

    /// <summary>
    /// Active employees (with or without application access) that may be assigned to work, by full name
    /// (T17). Only the id and full name: the search never matches user names.
    /// </summary>
    public async Task<PagedResult<EmployeeReference>> ListAssignableAsync(PageRequest paging, string? search, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);

        var query = db.Users.AsNoTracking().Where(user => user.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = "%" + EscapeLike(search.Trim()) + "%";
            query = query.Where(user => EF.Functions.ILike(user.FullName, pattern, @"\"));
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(user => user.FullName)
            .ThenBy(user => user.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(user => new EmployeeReference(user.Id, user.FullName))
            .ToListAsync(cancellationToken);

        return new PagedResult<EmployeeReference>(items, paging.Page, paging.PageSize, total);
    }

    public async Task<AdministrationResult<UserResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await FindResponseAsync(id, cancellationToken);
        return response is null ? AdministrationResult.NotFound<UserResponse>() : AdministrationResult.Ok<UserResponse>(response);
    }

    /// <summary>
    /// Creates a user. 403 <c>permission_delegation_forbidden</c> when the role grants a permission
    /// the caller (<paramref name="actorId"/>) doesn't hold.
    /// </summary>
    public async Task<AdministrationResult<UserResponse>> CreateAsync(Guid actorId, CreateUserRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Guid id;
        await using (var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken))
        {
            var role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == request.RoleId, cancellationToken);
            if (role is null)
            {
                return AdministrationResult.Invalid<UserResponse>("roleId", "The role doesn't exist.");
            }

            var actor = await PermissionDelegation.ActorPermissionsAsync(db, actorId, cancellationToken);
            if (!PermissionDelegation.Covers(actor, await PermissionDelegation.RolePermissionsAsync(db, role.Id, cancellationToken)))
            {
                return AdministrationResult.Forbidden<UserResponse>();
            }

            var user = new ApplicationUser
            {
                UserName = request.UserName.Trim(),
                FullName = request.FullName.Trim(),
                Email = Clean(request.Email),
                RoleId = request.RoleId,
                IsActive = true,
                CanLogin = request.CanLogin,
                MustChangePassword = request.CanLogin,
            };

            var result = request.CanLogin
                ? await userManager.CreateAsync(user, request.Password!)
                : await userManager.CreateAsync(user);
            if (!result.Succeeded)
            {
                return Failure<UserResponse>(result, passwordField: "password");
            }

            audit.Add(AuditActions.UserCreated, AuditEntityTypes.User, user.Id.ToString(), new Dictionary<string, object?>
            {
                ["userName"] = user.UserName,
                ["role"] = RoleValue(role.Id, role.Name),
                ["isActive"] = user.IsActive,
                ["canLogin"] = user.CanLogin,
            });
            await db.SaveChangesAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            id = user.Id;
        }

        db.ChangeTracker.Clear();
        return AdministrationResult.Ok<UserResponse>((await FindResponseAsync(id, cancellationToken))!);
    }

    /// <summary>
    /// Updates a user. 403 <c>permission_delegation_forbidden</c> unless the caller holds every
    /// permission of both the user's current role and the requested role. This also covers
    /// activation, deactivation and application-access changes, and applies to the caller's own account.
    /// </summary>
    public async Task<AdministrationResult<UserResponse>> UpdateAsync(Guid actorId, Guid id, UpdateUserRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using (var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken))
        {
            var user = await db.Users.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
            if (user is null)
            {
                return AdministrationResult.NotFound<UserResponse>();
            }

            var newRole = await db.Roles.AsNoTracking().SingleOrDefaultAsync(role => role.Id == request.RoleId, cancellationToken);
            if (newRole is null)
            {
                return AdministrationResult.Invalid<UserResponse>("roleId", "The role doesn't exist.");
            }

            var actor = await PermissionDelegation.ActorPermissionsAsync(db, actorId, cancellationToken);
            if (!PermissionDelegation.Covers(actor, await PermissionDelegation.RolePermissionsAsync(db, user.RoleId, cancellationToken))
                || !PermissionDelegation.Covers(actor, await PermissionDelegation.RolePermissionsAsync(db, newRole.Id, cancellationToken)))
            {
                return AdministrationResult.Forbidden<UserResponse>();
            }

            var changes = new Dictionary<string, object?>();
            if (user.RoleId != newRole.Id)
            {
                var oldRoleName = await db.Roles.Where(role => role.Id == user.RoleId).Select(role => role.Name).SingleAsync(cancellationToken);
                changes["role"] = AuditLog.Change(RoleValue(user.RoleId, oldRoleName), RoleValue(newRole.Id, newRole.Name));
            }

            if (user.IsActive != request.IsActive)
            {
                changes["isActive"] = AuditLog.Change(user.IsActive, request.IsActive);
            }

            if (user.CanLogin != request.CanLogin)
            {
                changes["canLogin"] = AuditLog.Change(user.CanLogin, request.CanLogin);
            }

            // Personal fields are recorded as changed, without their values (D002 minimisation).
            if (!string.Equals(user.FullName, request.FullName.Trim(), StringComparison.Ordinal))
            {
                changes["fullNameChanged"] = true;
            }

            if (!string.Equals(user.Email, Clean(request.Email), StringComparison.Ordinal))
            {
                changes["emailChanged"] = true;
            }

            // The client's version is the expected xmin. Identity's store re-attaches the user (Update),
            // which turns current values into original values, so both are set: a stale version is a 409.
            user.Version = request.Version;
            db.Entry(user).Property(candidate => candidate.Version).OriginalValue = request.Version;

            var endsSessions = user.RoleId != request.RoleId
                || (user.IsActive && !request.IsActive)
                || (user.CanLogin && !request.CanLogin);

            user.FullName = request.FullName.Trim();
            user.Email = Clean(request.Email);
            user.NormalizedEmail = userManager.NormalizeEmail(user.Email);
            user.RoleId = request.RoleId;
            user.IsActive = request.IsActive;
            user.CanLogin = request.CanLogin;

            // Added before Identity saves, so the entry is written by the same SaveChanges as the user row.
            audit.Add(AuditActions.UserUpdated, AuditEntityTypes.User, user.Id.ToString(), changes);

            var result = endsSessions ? await userManager.UpdateSecurityStampAsync(user) : await userManager.UpdateAsync(user);
            if (!result.Succeeded)
            {
                return Failure<UserResponse>(result, passwordField: "password");
            }

            if (await AdministratorInvariant.CountEligibleAdministratorsAsync(db, cancellationToken) == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return AdministrationResult.Conflict<UserResponse>(AdministrationErrorCodes.LastAdministrator);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();
        return AdministrationResult.Ok<UserResponse>((await FindResponseAsync(id, cancellationToken))!);
    }

    /// <summary>
    /// Sets a new password chosen by an administrator. The user must change it at the next sign-in,
    /// failed-login counters and lockout are cleared, and every existing session of the user ends.
    /// </summary>
    /// <remarks>
    /// 403 <c>permission_delegation_forbidden</c> unless the caller holds every permission of the
    /// user's role, so nobody can take over a more privileged account by resetting its password.
    /// </remarks>
    public async Task<AdministrationResult<Done>> ResetPasswordAsync(Guid actorId, Guid id, ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken);

        var user = await db.Users.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
        if (user is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        var actor = await PermissionDelegation.ActorPermissionsAsync(db, actorId, cancellationToken);
        if (!PermissionDelegation.Covers(actor, await PermissionDelegation.RolePermissionsAsync(db, user.RoleId, cancellationToken)))
        {
            return AdministrationResult.Forbidden<Done>();
        }

        foreach (var validator in userManager.PasswordValidators)
        {
            var validation = await validator.ValidateAsync(userManager, user, request.NewPassword);
            if (!validation.Succeeded)
            {
                return Failure<Done>(validation, passwordField: "newPassword");
            }
        }

        user.PasswordHash = userManager.PasswordHasher.HashPassword(user, request.NewPassword);
        user.MustChangePassword = true;
        user.AccessFailedCount = 0;
        user.LockoutEnd = null;

        // The entry records only that a reset happened; never the password or its hash.
        audit.Add(AuditActions.UserPasswordReset, AuditEntityTypes.User, user.Id.ToString(), new Dictionary<string, object?> { ["mustChangeAtNextSignIn"] = true, ["sessionsEnded"] = true });

        // Saves the changes above together with the new security stamp and the audit entry.
        var result = await userManager.UpdateSecurityStampAsync(user);
        if (!result.Succeeded)
        {
            return Failure<Done>(result, passwordField: "newPassword");
        }

        await transaction.CommitAsync(cancellationToken);
        return AdministrationResult.Ok<Done>(default);
    }

    private static Dictionary<string, object?> RoleValue(Guid id, string name) => new() { ["id"] = id, ["name"] = name };

    private async Task<UserResponse?> FindResponseAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Users
            .AsNoTracking()
            .Where(user => user.Id == id)
            .Select(user => new UserResponse(
                user.Id,
                user.UserName ?? string.Empty,
                user.FullName,
                user.Email,
                new RoleReference(user.RoleId, user.Role!.Name),
                user.IsActive,
                user.CanLogin,
                user.MustChangePassword,
                user.Version))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Maps Identity errors to the API's error model, by field. Messages never contain the password.</summary>
    private static AdministrationResult<T> Failure<T>(IdentityResult result, string passwordField)
    {
        var errors = result.Errors.ToList();
        var describer = new IdentityErrorDescriber();
        if (errors.Exists(error => error.Code == describer.ConcurrencyFailure().Code))
        {
            return AdministrationResult.Conflict<T>(AdministrationErrorCodes.ConcurrencyConflict);
        }

        if (errors.Exists(error => error.Code == describer.DuplicateUserName(string.Empty).Code))
        {
            return AdministrationResult.Conflict<T>(AdministrationErrorCodes.UserNameTaken);
        }

        var first = errors.FirstOrDefault();
        var field = first?.Code switch
        {
            null => "userName",
            var code when code.StartsWith("Password", StringComparison.Ordinal) => passwordField,
            var code when code.Contains("Email", StringComparison.Ordinal) => "email",
            _ => "userName",
        };
        return AdministrationResult.Invalid<T>(field, string.Join(" ", errors.Select(error => error.Description)));
    }

    /// <summary>
    /// For assigning employees to work (T15, D003): the active flag of each existing user among
    /// <paramref name="userIds"/> (unknown ids are absent). Users without login may be assigned; only
    /// <c>IsActive</c> matters. The rows are read <c>FOR SHARE</c> in id order, so inside the caller's
    /// transaction a concurrent deactivation waits until the assignment is committed.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, bool>> LockActiveStatesForAssignmentAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (userIds.Count == 0)
        {
            return new Dictionary<Guid, bool>();
        }

        var ids = userIds.Distinct().ToArray();
        var rows = await db.Database.SqlQuery<LockedActiveRow>(
            $"""SELECT "Id", "IsActive" FROM identity.users WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR SHARE""").ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Id, row => row.IsActive);
    }

    private static string EscapeLike(string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
