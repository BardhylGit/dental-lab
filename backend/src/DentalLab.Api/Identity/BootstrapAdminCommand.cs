using DentalLab.Infrastructure.Identity;

namespace DentalLab.Api.Identity;

/// <summary>
/// <c>DentalLab.Api bootstrap-admin</c>: creates the first administrator (ADR 0003, approved
/// 2026-12-03 as an explicit one-time command). It runs instead of the web server, with the
/// application's normal configuration (connection string from user-secrets or the secrets file).
/// The user name and initial password come from <c>Bootstrap:AdminUserName</c> and
/// <c>Bootstrap:AdminPassword</c>, normally given as environment variables for this one run
/// (<c>Bootstrap__AdminUserName</c>, <c>Bootstrap__AdminPassword</c>). It succeeds only while no user
/// exists, and the account must change its password on first sign-in.
/// </summary>
public static class BootstrapAdminCommand
{
    public const string Name = "bootstrap-admin";
    public const string UserNameKey = "Bootstrap:AdminUserName";
    public const string PasswordKey = "Bootstrap:AdminPassword";

    /// <summary>Removes the command from the arguments so the host doesn't treat it as configuration.</summary>
    public static bool IsRequested(string[] args, out string[] remainingArgs)
    {
        ArgumentNullException.ThrowIfNull(args);
        var requested = args.Length > 0 && string.Equals(args[0], Name, StringComparison.OrdinalIgnoreCase);
        remainingArgs = requested ? args[1..] : args;
        return requested;
    }

    /// <summary>Returns the process exit code. Never prints the password.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, IConfiguration configuration, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);

        var userName = configuration[UserNameKey];
        var password = configuration[PasswordKey];
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
        {
            await output.WriteLineAsync($"bootstrap-admin: set '{UserNameKey}' and '{PasswordKey}' (environment variables Bootstrap__AdminUserName and Bootstrap__AdminPassword).");
            return 2;
        }

        await using var scope = services.CreateAsyncScope();
        var bootstrapper = scope.ServiceProvider.GetRequiredService<AdminBootstrapper>();
        var result = await bootstrapper.CreateAsync(userName, password);

        if (!result.Succeeded)
        {
            await output.WriteLineAsync("bootstrap-admin: the administrator was not created.");
            foreach (var error in result.Errors)
            {
                await output.WriteLineAsync($"  - {error}");
            }

            return 1;
        }

        await output.WriteLineAsync($"bootstrap-admin: created administrator '{userName.Trim()}'. The password must be changed at first sign-in.");
        return 0;
    }
}
