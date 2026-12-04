using Microsoft.AspNetCore.Identity;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// Identity's standard sign-in gate: only active users with application access may sign in
/// (D003). A user who fails it gets the same generic login failure as a wrong password.
/// </summary>
internal sealed class ActiveUserConfirmation : IUserConfirmation<ApplicationUser>
{
    public Task<bool> IsConfirmedAsync(UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Task.FromResult(user.IsActive && user.CanLogin);
    }
}
