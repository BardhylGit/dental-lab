using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Persistence;
using DentalLab.Integration.Tests.Api;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace DentalLab.Integration.Tests.Database;

/// <summary>Creates roles and users directly through the application's services (test setup only).</summary>
internal static class IdentityTestData
{
    public const string Password = "correct-horse";

    public static async Task<Guid> CreateRoleAsync(IServiceProvider services, string name, params string[] permissions)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DentalLabDbContext>();
        var role = new Role { Id = Guid.NewGuid(), Name = name, NormalizedName = Role.Normalize(name) };
        role.Permissions.AddRange(permissions.Select(permission => new RolePermission { RoleId = role.Id, Permission = permission }));
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        return role.Id;
    }

    public static async Task<Guid> CreateUserAsync(IServiceProvider services, string userName, Guid roleId, Action<ApplicationUser>? configure = null, string password = Password)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = userName, FullName = userName, RoleId = roleId };
        configure?.Invoke(user);
        var result = await users.CreateAsync(user, password);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => error.Description)));
        return user.Id;
    }

    /// <summary>Antiforgery token, then login, like the SPA.</summary>
    public static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string userName, string password = Password)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        return await AuthTestSupport.PostAsync(client, "/api/auth/login", token, new { userName, password });
    }
}
