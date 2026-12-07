namespace DentalLab.Application.Identity;

/// <summary>
/// The current state of a user as read from the database on every authenticated request (D026):
/// account flags, the single role and that role's permissions. Never cached across requests and
/// never serialized to clients (it carries the security stamp).
/// </summary>
public sealed record UserAccess(
    Guid UserId,
    string UserName,
    string FullName,
    string? SecurityStamp,
    bool IsActive,
    bool CanLogin,
    bool MustChangePassword,
    Guid RoleId,
    string RoleName,
    IReadOnlySet<string> Permissions)
{
    /// <summary>An existing session stays valid only while the user is active and may log in (D003).</summary>
    public bool CanUseSession => IsActive && CanLogin;

    public bool HasPermission(string permission) => Permissions.Contains(permission);
}

/// <summary>Loads <see cref="UserAccess"/> from the database. One query; no caching.</summary>
public interface IUserAccessReader
{
    Task<UserAccess?> FindAsync(Guid userId, CancellationToken cancellationToken = default);
}
