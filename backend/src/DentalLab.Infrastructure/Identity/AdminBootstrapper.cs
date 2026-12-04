using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// Creates the first administrator account from operator-supplied credentials (ADR 0003, T06).
/// Runs only through the explicit <c>bootstrap-admin</c> command, never at application startup,
/// and only while no user exists. The account must change its password on first sign-in.
/// No password is ever hardcoded. Its administrator role is assigned in T07.
/// </summary>
public sealed class AdminBootstrapper(UserManager<ApplicationUser> userManager)
{
    public async Task<AdminBootstrapResult> CreateAsync(string userName, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);

        if (await userManager.Users.AnyAsync(cancellationToken))
        {
            return AdminBootstrapResult.Failed("Users already exist; the bootstrap administrator can only be created in an empty database.");
        }

        var admin = new ApplicationUser
        {
            UserName = userName.Trim(),
            IsActive = true,
            CanLogin = true,
            MustChangePassword = true,
        };

        var result = await userManager.CreateAsync(admin, password);
        return result.Succeeded
            ? AdminBootstrapResult.Created(admin.Id)
            : AdminBootstrapResult.Failed(result.Errors.Select(error => error.Description).ToArray());
    }
}

/// <summary>The outcome of <see cref="AdminBootstrapper.CreateAsync"/>. Never contains the password.</summary>
public sealed record AdminBootstrapResult(bool Succeeded, Guid? UserId, IReadOnlyList<string> Errors)
{
    public static AdminBootstrapResult Created(Guid userId) => new(true, userId, []);

    public static AdminBootstrapResult Failed(params string[] errors) => new(false, null, errors);
}
