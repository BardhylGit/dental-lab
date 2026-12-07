using DentalLab.Application.Common;
using DentalLab.Application.Identity;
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
public sealed class UserAdministrationService(DentalLabDbContext db, UserManager<ApplicationUser> userManager)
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

    public async Task<AdministrationResult<UserResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await FindResponseAsync(id, cancellationToken);
        return response is null ? AdministrationResult.NotFound<UserResponse>() : AdministrationResult.Ok<UserResponse>(response);
    }

    public async Task<AdministrationResult<UserResponse>> CreateAsync(CreateUserRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Guid id;
        await using (var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken))
        {
            if (!await db.Roles.AnyAsync(role => role.Id == request.RoleId, cancellationToken))
            {
                return AdministrationResult.Invalid<UserResponse>("roleId", "The role doesn't exist.");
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

            await transaction.CommitAsync(cancellationToken);
            id = user.Id;
        }

        db.ChangeTracker.Clear();
        return AdministrationResult.Ok<UserResponse>((await FindResponseAsync(id, cancellationToken))!);
    }

    public async Task<AdministrationResult<UserResponse>> UpdateAsync(Guid id, UpdateUserRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using (var transaction = await AdministratorInvariant.BeginAsync(db, cancellationToken))
        {
            var user = await db.Users.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
            if (user is null)
            {
                return AdministrationResult.NotFound<UserResponse>();
            }

            if (!await db.Roles.AnyAsync(role => role.Id == request.RoleId, cancellationToken))
            {
                return AdministrationResult.Invalid<UserResponse>("roleId", "The role doesn't exist.");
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
    public async Task<AdministrationResult<Done>> ResetPasswordAsync(Guid id, ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await db.Users.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
        if (user is null)
        {
            return AdministrationResult.NotFound<Done>();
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

        // Saves the changes above together with the new security stamp.
        var result = await userManager.UpdateSecurityStampAsync(user);
        return result.Succeeded ? AdministrationResult.Ok<Done>(default) : Failure<Done>(result, passwordField: "newPassword");
    }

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

    private static string EscapeLike(string value) =>
        value.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
