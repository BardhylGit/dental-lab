using FluentValidation;

namespace DentalLab.Application.Identity;

/// <summary>Sign-in request (<c>POST /api/auth/login</c>).</summary>
public sealed record LoginRequest(string UserName, string Password);

/// <summary>Password change for the signed-in user (<c>POST /api/auth/change-password</c>).</summary>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>
/// The signed-in user (<c>GET /api/auth/me</c> and a successful login), read from the database on
/// each request. The frontend uses <see cref="Permissions"/> only to shape menus and screens; the API
/// enforces every permission itself (D026).
/// </summary>
public sealed record CurrentUserResponse(
    Guid Id,
    string UserName,
    string FullName,
    bool MustChangePassword,
    RoleReference Role,
    IReadOnlyList<string> Permissions)
{
    public static CurrentUserResponse From(UserAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        return new CurrentUserResponse(
            access.UserId,
            access.UserName,
            access.FullName,
            access.MustChangePassword,
            new RoleReference(access.RoleId, access.RoleName),
            [.. Identity.Permissions.All.Where(access.HasPermission)]);
    }
}

/// <summary>A role's identifier and display name.</summary>
public sealed record RoleReference(Guid Id, string Name);

/// <summary>An employee as other modules may show it (T17): no user name, role, e-mail or login data.</summary>
public sealed record EmployeeReference(Guid Id, string FullName);

/// <summary>Only shape checks; the password policy itself is enforced by ASP.NET Core Identity.</summary>
public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public const int MaxUserNameLength = 256;
    public const int MaxPasswordLength = 256;

    public LoginRequestValidator()
    {
        RuleFor(request => request.UserName).NotEmpty().MaximumLength(MaxUserNameLength);
        RuleFor(request => request.Password).NotEmpty().MaximumLength(MaxPasswordLength);
    }
}

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(request => request.CurrentPassword).NotEmpty().MaximumLength(LoginRequestValidator.MaxPasswordLength);
        RuleFor(request => request.NewPassword).NotEmpty().MaximumLength(LoginRequestValidator.MaxPasswordLength);
    }
}
