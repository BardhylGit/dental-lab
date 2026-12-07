using System.Net;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Authorization and session behavior (T07) against real PostgreSQL: deny by default, permissions
/// and account state read from the database on every request, immediate effect of changes, and the
/// mandatory password change.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class AccessControlTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    public static TheoryData<string, string> AdministrationEndpoints => new()
    {
        { "GET", "/api/users" },
        { "GET", $"/api/users/{Guid.Empty}" },
        { "GET", "/api/roles" },
        { "GET", $"/api/roles/{Guid.Empty}" },
        { "GET", "/api/permissions" },
        { "POST", "/api/users" },
        { "PUT", $"/api/users/{Guid.Empty}" },
        { "POST", $"/api/users/{Guid.Empty}/reset-password" },
        { "POST", "/api/roles" },
        { "PUT", $"/api/roles/{Guid.Empty}" },
        { "DELETE", $"/api/roles/{Guid.Empty}" },
    };

    [Theory]
    [MemberData(nameof(AdministrationEndpoints))]
    public async Task AdministrationEndpointsRequireSignInAndPermission(string method, string path)
    {
        var roleId = await CreateRoleAsync("Teknik", [.. Permissions.All.Except(Permissions.Administration)]);
        await CreateUserAsync("ana", roleId);
        var ana = await SignInAsync("ana");

        var body = method is "GET" or "DELETE" ? null : new { };
        using var anonymous = await SendAsync(NewClient(), new HttpMethod(method), path, body);
        using var withoutPermission = await SendAsync(ana, new HttpMethod(method), path, body);

        await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        await ProblemDetailsAssert.IsProblemAsync(withoutPermission, HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task MeReturnsTheRoleAndPermissionsInCatalogOrder()
    {
        var roleId = await CreateRoleAsync("Teknik", Permissions.OrdersEdit, Permissions.CustomersView, Permissions.OrdersView);
        var userId = await CreateUserAsync("ana", roleId, user => user.FullName = "Ana Hoxha");
        var ana = await SignInAsync("ana");

        var me = await GetJsonAsync(ana, "/api/auth/me");

        Assert.Equal(userId, me.GetProperty("id").GetGuid());
        Assert.Equal("ana", me.GetProperty("userName").GetString());
        Assert.Equal("Ana Hoxha", me.GetProperty("fullName").GetString());
        Assert.Equal(roleId, me.GetProperty("role").GetProperty("id").GetGuid());
        Assert.Equal("Teknik", me.GetProperty("role").GetProperty("name").GetString());
        Assert.Equal([Permissions.CustomersView, Permissions.OrdersView, Permissions.OrdersEdit], me.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()!).ToArray());
    }

    [Fact]
    public async Task PermissionChangesApplyOnTheNextRequestWithoutSigningInAgain()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Personeli");
        await CreateUserAsync("hr", roleId);
        var hr = await SignInAsync("hr");

        using var before = await GetAsync(hr, "/api/users");
        using var grant = await SetRolePermissionsAsync(admin, roleId, Permissions.UsersManage);
        using var granted = await GetAsync(hr, "/api/users");
        var meGranted = await GetJsonAsync(hr, "/api/auth/me");
        using var revoke = await SetRolePermissionsAsync(admin, roleId);
        using var revoked = await GetAsync(hr, "/api/users");
        var meRevoked = await GetJsonAsync(hr, "/api/auth/me");

        Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
        Assert.Equal([Permissions.UsersManage], meGranted.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()!).ToArray());
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        Assert.Equal(0, meRevoked.GetProperty("permissions").GetArrayLength());
    }

    [Theory]
    [InlineData("role")]
    [InlineData("deactivate")]
    [InlineData("revoke-login")]
    public async Task AccountChangesEndExistingSessions(string change)
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik", Permissions.OrdersView);
        var otherRoleId = await CreateRoleAsync("Recepsion", Permissions.OrdersView);
        var userId = await CreateUserAsync("ana", roleId);
        var ana = await SignInAsync("ana");
        await GetJsonAsync(ana, "/api/auth/me");

        using var updated = await UpdateUserAsync(admin, userId, body =>
        {
            switch (change)
            {
                case "role": body["roleId"] = otherRoleId; break;
                case "deactivate": body["isActive"] = false; break;
                default: body["canLogin"] = false; break;
            }

            return body;
        });
        using var after = await GetAsync(ana, "/api/auth/me");

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        await ProblemDetailsAssert.IsProblemAsync(after, HttpStatusCode.Unauthorized, "unauthorized");
        await GetJsonAsync(admin, "/api/auth/me"); // other sessions are unaffected (asserts 200)
    }

    [Fact]
    public async Task NameChangesKeepTheSession()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik");
        var userId = await CreateUserAsync("ana", roleId);
        var ana = await SignInAsync("ana");

        using var updated = await UpdateUserAsync(admin, userId, body =>
        {
            body["fullName"] = "Ana Hoxha";
            return body;
        });
        var me = await GetJsonAsync(ana, "/api/auth/me");

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("Ana Hoxha", me.GetProperty("fullName").GetString());
    }

    [Theory]
    [InlineData("\"IsActive\" = false")]
    [InlineData("\"CanLogin\" = false")]
    public async Task AccountStateIsReadFromTheDatabaseOnEveryRequest(string assignment)
    {
        var roleId = await CreateRoleAsync("Teknik");
        var userId = await CreateUserAsync("ana", roleId);
        var ana = await SignInAsync("ana");

        // Changed behind the application's back: no security stamp renewal, no cached state.
        await Database.ExecuteAsync($"UPDATE identity.users SET {assignment} WHERE \"Id\" = '{userId}'");
        using var after = await GetAsync(ana, "/api/auth/me");

        await ProblemDetailsAssert.IsProblemAsync(after, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task DeletedUserLosesTheSession()
    {
        var roleId = await CreateRoleAsync("Teknik");
        var userId = await CreateUserAsync("ana", roleId);
        var ana = await SignInAsync("ana");

        await Database.ExecuteAsync($"DELETE FROM identity.users WHERE \"Id\" = '{userId}'");
        using var after = await GetAsync(ana, "/api/auth/me");

        await ProblemDetailsAssert.IsProblemAsync(after, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task PendingPasswordChangeAllowsOnlyTheAccountEndpoints()
    {
        var roleId = await CreateRoleAsync("Admins", [.. Permissions.All]);
        await CreateUserAsync("admin", roleId, user => user.MustChangePassword = true);
        var admin = await SignInAsync("admin");

        using var users = await GetAsync(admin, "/api/users");
        using var roles = await GetAsync(admin, "/api/roles");
        using var createRole = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "X", permissions = Array.Empty<string>() });
        using var me = await GetAsync(admin, "/api/auth/me");
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);

        await ProblemDetailsAssert.IsProblemAsync(users, HttpStatusCode.Forbidden, "password_change_required");
        await ProblemDetailsAssert.IsProblemAsync(roles, HttpStatusCode.Forbidden, "password_change_required");
        await ProblemDetailsAssert.IsProblemAsync(createRole, HttpStatusCode.Forbidden, "password_change_required");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.roles WHERE \"Name\" = 'X'"));

        using var change = await AuthTestSupport.PostAsync(admin, "/api/auth/change-password", token, new { currentPassword = Password, newPassword = "brand-new-secret" });
        using var afterChange = await GetAsync(admin, "/api/users");

        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        Assert.Equal(HttpStatusCode.OK, afterChange.StatusCode);
    }

    [Fact]
    public async Task PendingPasswordChangeStillAllowsLogout()
    {
        var roleId = await CreateRoleAsync("Teknik");
        await CreateUserAsync("ana", roleId, user => user.MustChangePassword = true);
        var ana = await SignInAsync("ana");

        using var logout = await SendAsync(ana, HttpMethod.Post, "/api/auth/logout");
        using var me = await GetAsync(ana, "/api/auth/me");

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task PendingPasswordChangeDoesNotBypassAccountState()
    {
        var roleId = await CreateRoleAsync("Teknik");
        var userId = await CreateUserAsync("ana", roleId, user => user.MustChangePassword = true);
        var ana = await SignInAsync("ana");
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(ana);

        await Database.ExecuteAsync($"UPDATE identity.users SET \"IsActive\" = false WHERE \"Id\" = '{userId}'");
        using var me = await GetAsync(ana, "/api/auth/me");
        using var change = await AuthTestSupport.PostAsync(ana, "/api/auth/change-password", token, new { currentPassword = Password, newPassword = "brand-new-secret" });

        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, change.StatusCode);
    }
}
