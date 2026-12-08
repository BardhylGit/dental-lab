using FluentValidation;

namespace DentalLab.Application.Identity;

// ---- Permissions ------------------------------------------------------------------------------

/// <summary>A catalog entry (<c>GET /api/permissions</c>); <see cref="Group"/> is for grouping in the UI.</summary>
public sealed record PermissionResponse(string Code, string Group);

// ---- Roles ------------------------------------------------------------------------------------

/// <summary>A role in the list (<c>GET /api/roles</c>).</summary>
public sealed record RoleSummaryResponse(Guid Id, string Name, string? Description, int PermissionCount, int UserCount);

/// <summary>A role with its permissions (<c>GET /api/roles/{id}</c>). <see cref="Version"/> is the optimistic-concurrency token.</summary>
public sealed record RoleResponse(Guid Id, string Name, string? Description, IReadOnlyList<string> Permissions, int UserCount, uint Version);

/// <summary><c>POST /api/roles</c>.</summary>
public sealed record CreateRoleRequest(string Name, string? Description, IReadOnlyList<string>? Permissions);

/// <summary><c>PUT /api/roles/{id}</c>: replaces the name, description and the whole permission set.</summary>
public sealed record UpdateRoleRequest(string Name, string? Description, IReadOnlyList<string>? Permissions, uint Version);

// ---- Users ------------------------------------------------------------------------------------

/// <summary>Filters for <c>GET /api/users</c> (bound from the query string next to the paging parameters).</summary>
public sealed record UserListFilter
{
    /// <summary>Matches the user name or full name (case-insensitive, contains).</summary>
    public string? Search { get; init; }

    public bool? IsActive { get; init; }
}

/// <summary>A user in the list (<c>GET /api/users</c>). Never contains password, stamp or token data.</summary>
public sealed record UserSummaryResponse(
    Guid Id,
    string UserName,
    string FullName,
    string? Email,
    RoleReference Role,
    bool IsActive,
    bool CanLogin,
    bool MustChangePassword);

/// <summary>A user (<c>GET /api/users/{id}</c>). <see cref="Version"/> is the optimistic-concurrency token.</summary>
public sealed record UserResponse(
    Guid Id,
    string UserName,
    string FullName,
    string? Email,
    RoleReference Role,
    bool IsActive,
    bool CanLogin,
    bool MustChangePassword,
    uint Version);

/// <summary>
/// <c>POST /api/users</c>. New users are active. An employee with <see cref="CanLogin"/> = false has
/// no password and can't sign in, but can be assigned work (D003). A user who can log in gets an
/// initial password that must be changed at first sign-in.
/// </summary>
public sealed record CreateUserRequest(string UserName, string FullName, string? Email, Guid RoleId, bool CanLogin, string? Password);

/// <summary><c>PUT /api/users/{id}</c>. The user name is the login identifier and isn't changed here.</summary>
public sealed record UpdateUserRequest(string FullName, string? Email, Guid RoleId, bool IsActive, bool CanLogin, uint Version);

/// <summary>
/// <c>POST /api/users/{id}/reset-password</c>: an administrator sets a new password. The user must
/// change it at the next sign-in, and all the user's existing sessions end.
/// </summary>
public sealed record ResetPasswordRequest(string NewPassword);

// ---- Validators (shape only; the password policy is enforced by ASP.NET Core Identity) -----------

public static class AdministrationLimits
{
    public const int MaxRoleNameLength = 100;
    public const int MaxRoleDescriptionLength = 500;
    public const int MaxFullNameLength = 200;
    public const int MaxEmailLength = 256;
}

public sealed class CreateRoleRequestValidator : AbstractValidator<CreateRoleRequest>
{
    public CreateRoleRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(AdministrationLimits.MaxRoleNameLength).Must(PermissionRules.NotBlank).WithMessage("The name must not be blank.");
        RuleFor(request => request.Description).MaximumLength(AdministrationLimits.MaxRoleDescriptionLength);
        RuleFor(request => request.Permissions).NotNull().Must(PermissionRules.AllDefined).WithMessage(PermissionRules.UnknownMessage)
            .Must(PermissionRules.NoDuplicates).WithMessage(PermissionRules.DuplicateMessage);
    }
}

public sealed class UpdateRoleRequestValidator : AbstractValidator<UpdateRoleRequest>
{
    public UpdateRoleRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(AdministrationLimits.MaxRoleNameLength).Must(PermissionRules.NotBlank).WithMessage("The name must not be blank.");
        RuleFor(request => request.Description).MaximumLength(AdministrationLimits.MaxRoleDescriptionLength);
        RuleFor(request => request.Permissions).NotNull().Must(PermissionRules.AllDefined).WithMessage(PermissionRules.UnknownMessage)
            .Must(PermissionRules.NoDuplicates).WithMessage(PermissionRules.DuplicateMessage);
    }
}

public sealed class CreateUserRequestValidator : AbstractValidator<CreateUserRequest>
{
    public CreateUserRequestValidator()
    {
        RuleFor(request => request.UserName).NotEmpty().MaximumLength(LoginRequestValidator.MaxUserNameLength);
        RuleFor(request => request.FullName).NotEmpty().MaximumLength(AdministrationLimits.MaxFullNameLength).Must(PermissionRules.NotBlank).WithMessage("The full name must not be blank.");
        RuleFor(request => request.Email).MaximumLength(AdministrationLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrEmpty(request.Email));
        RuleFor(request => request.RoleId).NotEmpty();
        RuleFor(request => request.Password).NotEmpty().MaximumLength(LoginRequestValidator.MaxPasswordLength).When(request => request.CanLogin)
            .WithMessage("A user who can log in needs an initial password.");
        RuleFor(request => request.Password).Empty().When(request => !request.CanLogin)
            .WithMessage("A user without application access has no password.");
    }
}

public sealed class UpdateUserRequestValidator : AbstractValidator<UpdateUserRequest>
{
    public UpdateUserRequestValidator()
    {
        RuleFor(request => request.FullName).NotEmpty().MaximumLength(AdministrationLimits.MaxFullNameLength).Must(PermissionRules.NotBlank).WithMessage("The full name must not be blank.");
        RuleFor(request => request.Email).MaximumLength(AdministrationLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrEmpty(request.Email));
        RuleFor(request => request.RoleId).NotEmpty();
    }
}

public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator()
    {
        RuleFor(request => request.NewPassword).NotEmpty().MaximumLength(LoginRequestValidator.MaxPasswordLength);
    }
}

public sealed class UserListFilterValidator : AbstractValidator<UserListFilter>
{
    public UserListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(LoginRequestValidator.MaxUserNameLength);
    }
}

internal static class PermissionRules
{
    public const string UnknownMessage = "Every permission must be an identifier from the permission catalog.";
    public const string DuplicateMessage = "A permission may be listed only once.";

    public static bool AllDefined(IReadOnlyList<string>? permissions) => permissions is null || permissions.All(Permissions.IsDefined);

    public static bool NoDuplicates(IReadOnlyList<string>? permissions) =>
        permissions is null || permissions.Distinct(StringComparer.Ordinal).Count() == permissions.Count;

    public static bool NotBlank(string? value) => value is null || value.Trim().Length > 0;
}

// ---- Service results --------------------------------------------------------------------------

/// <summary>How an administration operation failed; the API maps it to a status code.</summary>
public enum AdministrationFailure
{
    NotFound,
    Conflict,
    Invalid,

    /// <summary>The caller has the endpoint permission but may not make this particular change (403).</summary>
    Forbidden,
}

/// <summary>A failed administration operation, with a stable error code (see <see cref="AdministrationErrorCodes"/>).</summary>
public sealed record AdministrationError(AdministrationFailure Kind, string Code, string? Field = null, string? Message = null);

/// <summary>Stable error codes of role and user administration (returned as ProblemDetails <c>code</c>).</summary>
public static class AdministrationErrorCodes
{
    public const string NotFound = "not_found";
    public const string ValidationFailed = "validation_failed";
    public const string ConcurrencyConflict = "concurrency_conflict";

    /// <summary>The operation would leave no active user holding Users.Manage and Roles.Manage.</summary>
    public const string LastAdministrator = "last_administrator";

    /// <summary>The role still has users and can't be deleted.</summary>
    public const string RoleInUse = "role_in_use";

    public const string RoleNameTaken = "role_name_taken";
    public const string UserNameTaken = "user_name_taken";

    /// <summary>
    /// 403: the change involves permissions the caller doesn't hold (permission-subset rule, T08
    /// security fix): a role or user may only be created, changed, deleted or reset by someone whose
    /// own permissions include all of the role's permissions.
    /// </summary>
    public const string PermissionDelegationForbidden = "permission_delegation_forbidden";
}

/// <summary>The outcome of an administration operation: a value or an <see cref="AdministrationError"/>.</summary>
public sealed class AdministrationResult<T>
{
    internal AdministrationResult(T? value, AdministrationError? error)
    {
        Value = value;
        Error = error;
    }

    public T? Value { get; }

    public AdministrationError? Error { get; }

    public bool Succeeded => Error is null;
}

/// <summary>Factories for <see cref="AdministrationResult{T}"/>.</summary>
public static class AdministrationResult
{
    public static AdministrationResult<T> Ok<T>(T value) => new(value, null);

    public static AdministrationResult<T> Fail<T>(AdministrationError error) => new(default, error);

    public static AdministrationResult<T> NotFound<T>() => Fail<T>(new AdministrationError(AdministrationFailure.NotFound, AdministrationErrorCodes.NotFound));

    public static AdministrationResult<T> Conflict<T>(string code) => Fail<T>(new AdministrationError(AdministrationFailure.Conflict, code));

    public static AdministrationResult<T> Forbidden<T>() =>
        Fail<T>(new AdministrationError(AdministrationFailure.Forbidden, AdministrationErrorCodes.PermissionDelegationForbidden));

    public static AdministrationResult<T> Invalid<T>(string field, string message) =>
        Fail<T>(new AdministrationError(AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, field, message));
}

/// <summary>A result without a value (204 responses).</summary>
public readonly record struct Done;
