using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace DentalLab.Integration.Tests.Database;

/// <summary>The bootstrap administrator with its role and permissions (T07) against real PostgreSQL.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class BootstrapAdministratorTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    [Fact]
    public async Task BootstrapCreatesTheAdministratorRoleWithEveryPermission()
    {
        var result = await BootstrapAsync("admin", "initial-secret");

        Assert.True(result.Succeeded);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.roles"));
        Assert.Equal((long)Permissions.All.Count, await Database.ScalarAsync<long>(
            "SELECT count(*) FROM identity.role_permissions p JOIN identity.roles r ON r.\"Id\" = p.\"RoleId\" WHERE r.\"Name\" = 'Administrator'"));
        Assert.True(await Database.ScalarAsync<bool>(
            $"SELECT u.\"MustChangePassword\" AND u.\"IsActive\" AND u.\"CanLogin\" AND r.\"Name\" = 'Administrator' AND u.\"FullName\" = 'admin' FROM identity.users u JOIN identity.roles r ON r.\"Id\" = u.\"RoleId\" WHERE u.\"Id\" = '{result.UserId}'"));

        var admin = await SignInAsync("admin", "initial-secret");
        var me = await GetJsonAsync(admin, "/api/auth/me");
        Assert.Equal(Permissions.All, me.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()!).ToList());
        Assert.Equal("Administrator", me.GetProperty("role").GetProperty("name").GetString());
    }

    [Fact]
    public async Task FailedBootstrapLeavesNothingBehind()
    {
        var result = await BootstrapAsync("admin", "12345"); // rejected by the password policy after the role was written

        Assert.False(result.Succeeded);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.users"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.roles"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.role_permissions"));
    }

    [Fact]
    public async Task BootstrapCompletesAnExistingAdministratorRole()
    {
        var roleId = await CreateRoleAsync("administrator", Permissions.OrdersView);

        var result = await BootstrapAsync("admin", "initial-secret");

        Assert.True(result.Succeeded);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.roles"));
        Assert.Equal((long)Permissions.All.Count, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.role_permissions WHERE \"RoleId\" = '{roleId}'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.users WHERE \"RoleId\" = '{roleId}'"));
    }

    [Fact]
    public async Task BootstrapRunsOnlyOnceEvenConcurrently()
    {
        var results = await Task.WhenAll(
            BootstrapAsync("admin", "initial-secret"),
            BootstrapAsync("admin2", "another-secret"));
        var again = await BootstrapAsync("admin3", "third-secret");

        Assert.Single(results, result => result.Succeeded);
        Assert.False(again.Succeeded);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.users"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.roles"));
    }

    private async Task<AdminBootstrapResult> BootstrapAsync(string userName, string password)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AdminBootstrapper>().CreateAsync(userName, password);
    }
}
