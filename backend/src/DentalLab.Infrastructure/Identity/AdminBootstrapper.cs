using DentalLab.Application.Audit;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// Creates the first administrator from operator-supplied credentials (ADR 0003, T06, T07).
/// Runs only through the explicit <c>bootstrap-admin</c> command, never at application startup,
/// and only while no user exists. No password is ever hardcoded, and the account must change its
/// password on first sign-in.
/// </summary>
/// <remarks>
/// Atomic (T07): in one transaction it creates the <see cref="AdministratorRoleName"/> role, or
/// completes it if it already exists, grants it every catalog permission, and creates the user with
/// that role. If any step fails, the transaction rolls back and nothing remains. The
/// identity-administration lock (<see cref="AdministratorInvariant"/>) also makes two concurrent runs
/// create at most one administrator.
/// </remarks>
public sealed class AdminBootstrapper(DentalLabDbContext db, UserManager<ApplicationUser> userManager, AuditLog audit)
{
    /// <summary>The bootstrap role's display name. Only a label: authorization uses the role's permissions.</summary>
    public const string AdministratorRoleName = "Administrator";

    public const string AdministratorRoleDescription = "Roli fillestar i administratorit, me të gjitha të drejtat.";

    public async Task<AdminBootstrapResult> CreateAsync(string userName, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);

        await using var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken);

        if (await db.Users.AnyAsync(cancellationToken))
        {
            return AdminBootstrapResult.Failed("Users already exist; the bootstrap administrator can only be created in an empty database.");
        }

        var role = await EnsureAdministratorRoleAsync(cancellationToken);

        var admin = new ApplicationUser
        {
            UserName = userName.Trim(),
            FullName = userName.Trim(),
            RoleId = role.Id,
            IsActive = true,
            CanLogin = true,
            MustChangePassword = true,
        };

        var result = await userManager.CreateAsync(admin, password);
        if (!result.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);
            return AdminBootstrapResult.Failed(result.Errors.Select(error => error.Description).ToArray());
        }

        // No actor: the command runs outside any user session (T09).
        audit.Add(AuditActions.UserCreated, AuditEntityTypes.User, admin.Id.ToString(), new Dictionary<string, object?>
        {
            ["userName"] = admin.UserName,
            ["role"] = new Dictionary<string, object?> { ["id"] = role.Id, ["name"] = role.Name },
            ["isActive"] = true,
            ["canLogin"] = true,
            ["source"] = "bootstrap-admin",
        });
        await db.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return AdminBootstrapResult.Created(admin.Id);
    }

    private async Task<Role> EnsureAdministratorRoleAsync(CancellationToken cancellationToken)
    {
        var normalizedName = Role.Normalize(AdministratorRoleName);
        var role = await db.Roles.Include(candidate => candidate.Permissions).SingleOrDefaultAsync(candidate => candidate.NormalizedName == normalizedName, cancellationToken);
        if (role is null)
        {
            role = new Role { Id = Guid.NewGuid(), Name = AdministratorRoleName, NormalizedName = normalizedName, Description = AdministratorRoleDescription };
            db.Roles.Add(role);
        }

        var granted = role.Permissions.Select(permission => permission.Permission).ToHashSet(StringComparer.Ordinal);
        role.Permissions.AddRange(Permissions.All.Where(permission => !granted.Contains(permission)).Select(permission => new RolePermission { RoleId = role.Id, Permission = permission }));

        await db.SaveChangesAsync(cancellationToken);
        return role;
    }
}

/// <summary>The outcome of <see cref="AdminBootstrapper.CreateAsync"/>. Never contains the password.</summary>
public sealed record AdminBootstrapResult(bool Succeeded, Guid? UserId, IReadOnlyList<string> Errors)
{
    public static AdminBootstrapResult Created(Guid userId) => new(true, userId, []);

    public static AdminBootstrapResult Failed(params string[] errors) => new(false, null, errors);
}
