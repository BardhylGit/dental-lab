using FluentValidation;

namespace DentalLab.Application.Identity;

/// <summary>Sign-in request (<c>POST /api/auth/login</c>).</summary>
public sealed record LoginRequest(string UserName, string Password);

/// <summary>Password change for the signed-in user (<c>POST /api/auth/change-password</c>).</summary>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>The signed-in user (<c>GET /api/auth/me</c> and a successful login).</summary>
public sealed record CurrentUserResponse(Guid Id, string UserName, bool MustChangePassword);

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
