using DentalLab.Application.Audit;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// Role management (T07): list, read, create, update (name, description and the whole permission
/// set) and delete. Permissions come only from the fixed catalog. Changes that could remove the last
/// administrator are rejected (<see cref="AdministratorInvariant"/>). Permission changes apply on the
/// users' next request, because permissions are read from the database on every request.
/// </summary>
/// <remarks>
/// Every change follows the permission-subset rule (<see cref="PermissionDelegation"/>) and is
/// audited in the same transaction (<see cref="AuditLog"/>).
/// </remarks>
public sealed class RoleAdministrationService(DentalLabDbContext db, AuditLog audit)
{
    public async Task<IReadOnlyList<RoleSummaryResponse>> ListAsync(CancellationToken cancellationToken)
    {
        return await db.Roles
            .AsNoTracking()
            .OrderBy(role => role.Name)
            .Select(role => new RoleSummaryResponse(
                role.Id,
                role.Name,
                role.Description,
                role.Permissions.Count,
                db.Users.Count(user => user.RoleId == role.Id)))
            .ToListAsync(cancellationToken);
    }

    public async Task<AdministrationResult<RoleResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await FindResponseAsync(id, cancellationToken);
        return response is null ? AdministrationResult.NotFound<RoleResponse>() : AdministrationResult.Ok<RoleResponse>(response);
    }

    /// <summary>
    /// Creates a role. 403 <c>permission_delegation_forbidden</c> when it would grant a permission the
    /// caller (<paramref name="actorId"/>) doesn't hold.
    /// </summary>
    public async Task<AdministrationResult<RoleResponse>> CreateAsync(Guid actorId, CreateRoleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var requested = request.Permissions ?? [];
        Guid id;
        await using (var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken))
        {
            var actor = await PermissionDelegation.ActorPermissionsAsync(db, actorId, cancellationToken);
            if (!PermissionDelegation.Covers(actor, requested))
            {
                return AdministrationResult.Forbidden<RoleResponse>();
            }

            var name = request.Name.Trim();
            var normalizedName = Role.Normalize(name);
            if (await db.Roles.AnyAsync(role => role.NormalizedName == normalizedName, cancellationToken))
            {
                return AdministrationResult.Conflict<RoleResponse>(AdministrationErrorCodes.RoleNameTaken);
            }

            var role = new Role { Id = Guid.NewGuid(), Name = name, NormalizedName = normalizedName, Description = Clean(request.Description) };
            role.Permissions.AddRange(requested.Select(permission => new RolePermission { RoleId = role.Id, Permission = permission }));
            db.Roles.Add(role);
            audit.Add(AuditActions.RoleCreated, AuditEntityTypes.Role, role.Id.ToString(), new Dictionary<string, object?>
            {
                ["name"] = role.Name,
                ["permissions"] = Ordered(requested),
            });

            if (!await TrySaveAsync(cancellationToken))
            {
                return AdministrationResult.Conflict<RoleResponse>(AdministrationErrorCodes.RoleNameTaken);
            }

            await transaction.CommitAsync(cancellationToken);
            id = role.Id;
        }

        db.ChangeTracker.Clear();
        return AdministrationResult.Ok<RoleResponse>((await FindResponseAsync(id, cancellationToken))!);
    }

    /// <summary>
    /// Replaces name, description and permissions. 403 <c>permission_delegation_forbidden</c> unless
    /// the caller holds every permission of the role, both before and after the change.
    /// </summary>
    public async Task<AdministrationResult<RoleResponse>> UpdateAsync(Guid actorId, Guid id, UpdateRoleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var requested = request.Permissions ?? [];
        await using (var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken))
        {
            var role = await db.Roles.Include(candidate => candidate.Permissions).SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
            if (role is null)
            {
                return AdministrationResult.NotFound<RoleResponse>();
            }

            var before = role.Permissions.Select(permission => permission.Permission).ToList();
            var actor = await PermissionDelegation.ActorPermissionsAsync(db, actorId, cancellationToken);
            if (!PermissionDelegation.Covers(actor, before) || !PermissionDelegation.Covers(actor, requested))
            {
                return AdministrationResult.Forbidden<RoleResponse>();
            }

            var name = request.Name.Trim();
            var normalizedName = Role.Normalize(name);
            if (await db.Roles.AnyAsync(other => other.Id != id && other.NormalizedName == normalizedName, cancellationToken))
            {
                return AdministrationResult.Conflict<RoleResponse>(AdministrationErrorCodes.RoleNameTaken);
            }

            var changes = new Dictionary<string, object?>();
            if (!string.Equals(role.Name, name, StringComparison.Ordinal))
            {
                changes["name"] = AuditLog.Change(role.Name, name);
            }

            var description = Clean(request.Description);
            if (!string.Equals(role.Description, description, StringComparison.Ordinal))
            {
                changes["description"] = AuditLog.Change(role.Description, description);
            }

            var added = Ordered(requested.Except(before, StringComparer.Ordinal));
            var removed = Ordered(before.Except(requested, StringComparer.Ordinal));
            if (added.Count > 0 || removed.Count > 0)
            {
                changes["permissionsAdded"] = added;
                changes["permissionsRemoved"] = removed;
            }

            role.Name = name;
            role.NormalizedName = normalizedName;
            role.Description = description;
            ReplacePermissions(role, requested);
            audit.Add(AuditActions.RoleUpdated, AuditEntityTypes.Role, role.Id.ToString(), changes);

            // The role row is always written, with the client's version as the expected xmin: a stale
            // version is a 409 even when only the permission set changed.
            var entry = db.Entry(role);
            entry.Property(candidate => candidate.Version).OriginalValue = request.Version;
            entry.State = EntityState.Modified;

            if (!await TrySaveAsync(cancellationToken))
            {
                return AdministrationResult.Conflict<RoleResponse>(AdministrationErrorCodes.RoleNameTaken);
            }

            if (await AdministratorInvariant.CountEligibleAdministratorsAsync(db, cancellationToken) == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return AdministrationResult.Conflict<RoleResponse>(AdministrationErrorCodes.LastAdministrator);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();
        return AdministrationResult.Ok<RoleResponse>((await FindResponseAsync(id, cancellationToken))!);
    }

    /// <summary>
    /// Deletes a role that has no users. Users always have exactly one role, so a role in use must
    /// first be replaced on its users (409 <c>role_in_use</c>).
    /// </summary>
    public async Task<AdministrationResult<Done>> DeleteAsync(Guid actorId, Guid id, CancellationToken cancellationToken)
    {
        await using var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken);

        var role = await db.Roles.Include(candidate => candidate.Permissions).SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
        if (role is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        var permissions = role.Permissions.Select(permission => permission.Permission).ToList();
        var actor = await PermissionDelegation.ActorPermissionsAsync(db, actorId, cancellationToken);
        if (!PermissionDelegation.Covers(actor, permissions))
        {
            return AdministrationResult.Forbidden<Done>();
        }

        if (await db.Users.AnyAsync(user => user.RoleId == id, cancellationToken))
        {
            return AdministrationResult.Conflict<Done>(AdministrationErrorCodes.RoleInUse);
        }

        db.Roles.Remove(role);
        audit.Add(AuditActions.RoleDeleted, AuditEntityTypes.Role, role.Id.ToString(), new Dictionary<string, object?>
        {
            ["name"] = role.Name,
            ["permissions"] = Ordered(permissions),
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AdministrationResult.Ok<Done>(default);
    }

    /// <summary>The catalog, in catalog order.</summary>
    public static IReadOnlyList<PermissionResponse> Catalog() =>
        [.. Permissions.All.Select(permission => new PermissionResponse(permission, Permissions.GroupOf(permission)))];

    private static void ReplacePermissions(Role role, IReadOnlyList<string> requested)
    {
        var wanted = requested.ToHashSet(StringComparer.Ordinal);
        role.Permissions.RemoveAll(permission => !wanted.Contains(permission.Permission));
        var kept = role.Permissions.Select(permission => permission.Permission).ToHashSet(StringComparer.Ordinal);
        role.Permissions.AddRange(wanted.Where(permission => !kept.Contains(permission)).Select(permission => new RolePermission { RoleId = role.Id, Permission = permission }));
    }

    private async Task<RoleResponse?> FindResponseAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await db.Roles
            .AsNoTracking()
            .Where(role => role.Id == id)
            .Select(role => new
            {
                role.Id,
                role.Name,
                role.Description,
                role.Version,
                Permissions = role.Permissions.Select(permission => permission.Permission).ToList(),
                UserCount = db.Users.Count(user => user.RoleId == role.Id),
            })
            .SingleOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new RoleResponse(row.Id, row.Name, row.Description, [.. Permissions.All.Where(row.Permissions.Contains)], row.UserCount, row.Version);
    }

    /// <summary>False when the unique role name was taken concurrently (PostgreSQL 23505).</summary>
    private async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Permissions in catalog order (for stable audit values).</summary>
    private static List<string> Ordered(IEnumerable<string> permissions)
    {
        var set = permissions.ToHashSet(StringComparer.Ordinal);
        return [.. Permissions.All.Where(set.Contains)];
    }
}
