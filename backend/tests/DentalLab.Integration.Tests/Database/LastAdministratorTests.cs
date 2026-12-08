using System.Net;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Last-administrator protection (T07): at least one active user with application access whose role
/// grants both Users.Manage and Roles.Manage must always remain, also under concurrent requests.
/// Eligibility depends on permissions, never on the role's name.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class LastAdministratorTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private const string EligibleAdministrators = """
        SELECT count(*) FROM identity.users u
        WHERE u."IsActive" AND u."CanLogin"
          AND (SELECT count(*) FROM identity.role_permissions p WHERE p."RoleId" = u."RoleId" AND p."Permission" IN ('Users.Manage', 'Roles.Manage')) = 2
        """;

    [Theory]
    [InlineData("deactivate")]
    [InlineData("revoke-login")]
    [InlineData("role")]
    public async Task TheLastAdministratorCannotBeDisabledOrMovedToAnotherRole(string change)
    {
        var adminId = await CreateAdministratorAsync("admin");
        var plainRole = await CreateRoleAsync("Teknik", Permissions.UsersManage);
        var admin = await SignInAsync("admin");

        using var response = await UpdateUserAsync(admin, adminId, body =>
        {
            switch (change)
            {
                case "deactivate": body["isActive"] = false; break;
                case "revoke-login": body["canLogin"] = false; break;
                default: body["roleId"] = plainRole; break;
            }

            return body;
        });

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "last_administrator");
        Assert.Equal(1L, await Database.ScalarAsync<long>(EligibleAdministrators));
        await GetJsonAsync(admin, "/api/auth/me"); // nothing changed, the session continues
    }

    [Theory]
    [InlineData(Permissions.UsersManage)]
    [InlineData(Permissions.RolesManage)]
    public async Task TheLastAdministratorRoleKeepsItsAdministrationPermissions(string removed)
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = (await GetJsonAsync(admin, $"/api/users/{adminId}")).GetProperty("role").GetProperty("id").GetGuid();

        using var response = await SetRolePermissionsAsync(admin, roleId, [.. Permissions.All.Where(permission => permission != removed)]);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "last_administrator");
        Assert.Equal((long)Permissions.All.Count, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.role_permissions WHERE \"RoleId\" = '{roleId}'"));
    }

    [Fact]
    public async Task AnotherEligibleAdministratorAllowsTheChange()
    {
        var firstId = await CreateAdministratorAsync("first");
        await CreateAdministratorAsync("second");
        var first = await SignInAsync("first");

        using var response = await UpdateUserAsync(first, firstId, body =>
        {
            body["isActive"] = false;
            return body;
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1L, await Database.ScalarAsync<long>(EligibleAdministrators));
    }

    [Fact]
    public async Task EligibilityDependsOnPermissionsNotOnTheRoleName()
    {
        // A role called "Administrator" without the permissions doesn't count; a differently named role with them does.
        var fakeAdmins = await CreateRoleAsync("Administrator", Permissions.UsersManage);
        var realAdmins = await CreateRoleAsync("Zyra", Permissions.UsersManage, Permissions.RolesManage);
        var realId = await CreateUserAsync("real", realAdmins);
        await CreateUserAsync("fake", fakeAdmins);
        var real = await SignInAsync("real");

        using var response = await UpdateUserAsync(real, realId, body =>
        {
            body["isActive"] = false;
            return body;
        });

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "last_administrator");
    }

    [Fact]
    public async Task ConcurrentDeactivationsLeaveOneAdministrator()
    {
        // Since the permission-subset rule (T08 fix) only an administrator can change an administrator,
        // so the two administrators deactivate each other at the same time.
        var firstId = await CreateAdministratorAsync("first");
        var secondId = await CreateAdministratorAsync("second");
        var first = await SignInAsync("first");
        var second = await SignInAsync("second");
        var secondDeactivation = await DeactivationAsync(first, secondId);
        var firstDeactivation = await DeactivationAsync(second, firstId);

        // Two different requests, each valid on its own, that would together remove every administrator.
        var responses = await Task.WhenAll(
            SendAsync(first, HttpMethod.Put, $"/api/users/{secondId}", secondDeactivation),
            SendAsync(second, HttpMethod.Put, $"/api/users/{firstId}", firstDeactivation));

        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            await AssertLoserIsRejectedAsync(responses.Single(response => response.StatusCode != HttpStatusCode.OK));
            Assert.Equal(1L, await Database.ScalarAsync<long>(EligibleAdministrators));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task ConcurrentPermissionRemovalsLeaveOneAdministrator()
    {
        // Each administrator removes the administration permissions from the other's role at the same time.
        var firstId = await CreateAdministratorAsync("first");
        var secondId = await CreateAdministratorAsync("second");
        var first = await SignInAsync("first");
        var second = await SignInAsync("second");
        var firstRole = await Database.ScalarAsync<Guid>($"SELECT \"RoleId\" FROM identity.users WHERE \"Id\" = '{firstId}'");
        var secondRole = await Database.ScalarAsync<Guid>($"SELECT \"RoleId\" FROM identity.users WHERE \"Id\" = '{secondId}'");
        var secondRoleRemoval = await PermissionRemovalAsync(first, secondRole);
        var firstRoleRemoval = await PermissionRemovalAsync(second, firstRole);

        var responses = await Task.WhenAll(
            SendAsync(first, HttpMethod.Put, $"/api/roles/{secondRole}", secondRoleRemoval),
            SendAsync(second, HttpMethod.Put, $"/api/roles/{firstRole}", firstRoleRemoval));

        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            await AssertLoserIsRejectedAsync(responses.Single(response => response.StatusCode != HttpStatusCode.OK));
            Assert.Equal(1L, await Database.ScalarAsync<long>(EligibleAdministrators));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    /// <summary>
    /// The request that lost the race is serialized after the winner, so its actor is no longer an
    /// administrator: 401 (session ended before authentication), 403 permission_delegation_forbidden
    /// (checked under the lock) or 409 last_administrator. Never a second success.
    /// </summary>
    private static async Task AssertLoserIsRejectedAsync(HttpResponseMessage response)
    {
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.Conflict });
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "permission_delegation_forbidden");
        }
        else if (response.StatusCode == HttpStatusCode.Conflict)
        {
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "last_administrator");
        }
    }

    private static async Task<object> DeactivationAsync(HttpClient client, Guid userId)
    {
        var current = await GetJsonAsync(client, $"/api/users/{userId}");
        return new
        {
            fullName = current.GetProperty("fullName").GetString(),
            roleId = current.GetProperty("role").GetProperty("id").GetGuid(),
            isActive = false,
            canLogin = true,
            version = current.GetProperty("version").GetUInt32(),
        };
    }

    private static async Task<object> PermissionRemovalAsync(HttpClient client, Guid roleId)
    {
        var current = await GetJsonAsync(client, $"/api/roles/{roleId}");
        return new
        {
            name = current.GetProperty("name").GetString(),
            permissions = new[] { Permissions.RolesManage },
            version = current.GetProperty("version").GetUInt32(),
        };
    }
}
