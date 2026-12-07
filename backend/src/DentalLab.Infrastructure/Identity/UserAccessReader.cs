using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// Reads the user's flags, role and permissions in one query, on every authenticated request
/// (D026). Nothing is cached, so changes apply on the next request.
/// </summary>
internal sealed class UserAccessReader(DentalLabDbContext db) : IUserAccessReader
{
    public async Task<UserAccess?> FindAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var row = await db.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => new
            {
                user.Id,
                user.UserName,
                user.FullName,
                user.SecurityStamp,
                user.IsActive,
                user.CanLogin,
                user.MustChangePassword,
                user.RoleId,
                RoleName = user.Role!.Name,
                Permissions = db.RolePermissions.Where(permission => permission.RoleId == user.RoleId).Select(permission => permission.Permission).ToList(),
            })
            .SingleOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new UserAccess(
                row.Id,
                row.UserName ?? string.Empty,
                row.FullName,
                row.SecurityStamp,
                row.IsActive,
                row.CanLogin,
                row.MustChangePassword,
                row.RoleId,
                row.RoleName,
                row.Permissions.ToHashSet(StringComparer.Ordinal));
    }
}
