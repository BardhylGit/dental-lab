using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace DentalLab.Infrastructure.Identity;

/// <summary>ASP.NET Core Identity over the single DbContext, with the approved account policy (T06).</summary>
public static class IdentityConfiguration
{
    /// <summary>Minimum password length (approved 2026-12-03: length only, no forced character classes).</summary>
    public const int RequiredPasswordLength = 6;

    /// <summary>Failed sign-ins before the account is locked.</summary>
    public const int MaxFailedAccessAttempts = 5;

    /// <summary>How long a locked account stays locked.</summary>
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Registers the user store, user manager and sign-in gate. The API adds the sign-in manager
    /// and the authentication cookie on the returned builder.
    /// </summary>
    public static IdentityBuilder AddDentalLabIdentity(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped<AdminBootstrapper>();
        services.AddScoped<IUserAccessReader, UserAccessReader>();
        services.AddScoped<RoleAdministrationService>();
        services.AddScoped<UserAdministrationService>();
        services.AddScoped<AuditLog>();

        return services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                options.Password.RequiredLength = RequiredPasswordLength;
                options.Password.RequiredUniqueChars = 1;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;

                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = MaxFailedAccessAttempts;
                options.Lockout.DefaultLockoutTimeSpan = LockoutDuration;

                options.User.RequireUniqueEmail = false;
                // Required for the sign-in gate below: Identity calls IUserConfirmation only when this is on.
                // "Confirmed" here means active with application access (ActiveUserConfirmation), not email.
                options.SignIn.RequireConfirmedAccount = true;
                options.SignIn.RequireConfirmedEmail = false;
            })
            .AddEntityFrameworkStores<DentalLabDbContext>()
            .AddUserConfirmation<ActiveUserConfirmation>();
    }
}
