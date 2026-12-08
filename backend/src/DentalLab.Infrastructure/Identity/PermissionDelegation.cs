using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// The permission-subset rule (T08 security fix, ADR 0003): an administrator may create, change,
/// delete, assign or reset only what lies within their own permissions. Concretely, every permission
/// of the role involved (the role being created, changed or deleted, its requested new permission
/// set, a user's current role and requested role) must be one the caller's own role grants. Nobody
/// can therefore give anyone, including themselves, a permission they don't hold, or act on an
/// account that is more privileged than they are.
/// </summary>
/// <remarks>
/// The caller's permissions are read from the database inside the transaction that already holds the
/// identity-administration lock (<see cref="AdministratorInvariant"/>). Every change to roles,
/// permissions and role assignments takes the same lock, so neither the caller's nor the target's
/// permissions can change between this check and the commit. Role names play no part, and a caller
/// holding every catalog permission keeps every capability.
/// </remarks>
internal static class PermissionDelegation
{
    /// <summary>
    /// The caller's current permissions. Empty for a caller who no longer exists, is inactive or has
    /// lost application access since the request was authorized.
    /// </summary>
    public static async Task<HashSet<string>> ActorPermissionsAsync(DentalLabDbContext db, Guid actorId, CancellationToken cancellationToken)
    {
        var permissions = await db.Users
            .Where(user => user.Id == actorId && user.IsActive && user.CanLogin)
            .SelectMany(user => db.RolePermissions.Where(permission => permission.RoleId == user.RoleId).Select(permission => permission.Permission))
            .ToListAsync(cancellationToken);
        return permissions.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The permissions a role grants (empty for an unknown role).</summary>
    public static async Task<List<string>> RolePermissionsAsync(DentalLabDbContext db, Guid roleId, CancellationToken cancellationToken) =>
        await db.RolePermissions
            .Where(permission => permission.RoleId == roleId)
            .Select(permission => permission.Permission)
            .ToListAsync(cancellationToken);

    /// <summary>True when the caller holds every permission in <paramref name="target"/>.</summary>
    public static bool Covers(IReadOnlySet<string> actor, IEnumerable<string> target) => target.All(actor.Contains);
}
