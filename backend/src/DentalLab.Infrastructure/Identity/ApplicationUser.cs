using Microsoft.AspNetCore.Identity;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// An employee account (D003): every employee is a user. Identity keeps it in the infrastructure
/// layer; the domain never depends on ASP.NET Core Identity. The single role per user (RoleId) is
/// added in T07.
/// </summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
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
    /// Set for the bootstrap administrator (and, later, after a password reset): the user must
    /// change the password before working (ADR 0003).
    /// </summary>
    public bool MustChangePassword { get; set; }
}
