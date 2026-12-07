using Microsoft.AspNetCore.Identity;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// An employee account (D003): every employee is a user, with exactly one application role (D026).
/// Identity keeps it in the infrastructure layer; the domain never depends on ASP.NET Core Identity.
/// </summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
    /// <summary>The employee's display name.</summary>
    public string FullName { get; set; } = string.Empty;

    /// <summary>
    /// Inactive users can't sign in and can't receive new work; history is kept (D003).
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Employees without application access (D003): they can't sign in, but can still be
    /// assigned to orders. Independent of <see cref="IsActive"/>.
    /// </summary>
    public bool CanLogin { get; set; } = true;

    /// <summary>
    /// Set for the bootstrap administrator, new users with a password and after an administrative
    /// password reset: until the password is changed, only the endpoints needed to change it work.
    /// </summary>
    public bool MustChangePassword { get; set; }

    /// <summary>The user's single role (D026).</summary>
    public Guid RoleId { get; set; }

    public Role? Role { get; set; }

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>), exposed as <c>version</c>.</summary>
    public uint Version { get; set; }
}
