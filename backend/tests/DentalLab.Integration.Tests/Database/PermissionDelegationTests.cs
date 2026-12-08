using System.Net;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The permission-subset rule (T08 security fix): nobody can create, change, delete, assign or reset
/// anything involving permissions they don't hold, including on their own role and account. Covers
/// the two confirmed escalation scenarios, delegated administration within the subset, more
/// privileged targets and the race with a concurrent reduction of the caller's own permissions.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class PermissionDelegationTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private const string Forbidden = "permission_delegation_forbidden";

    // ---- Confirmed scenario 1: Users.Manage alone could hand out or take over any role -----------

    [Fact]
    public async Task UsersManageAloneCannotCreateAUserWithAMorePrivilegedRole()
    {
        await CreateAdministratorAsync("admin");
        var adminRole = await Database.ScalarAsync<Guid>("SELECT \"RoleId\" FROM identity.users WHERE \"UserName\" = 'admin'");
        var hrRole = await CreateRoleAsync("HR", Permissions.UsersManage);
        await CreateUserAsync("hr", hrRole);
        var hr = await SignInAsync("hr");

        using var response = await SendAsync(hr, HttpMethod.Post, "/api/users", new { userName = "mole", fullName = "Mole", roleId = adminRole, canLogin = true, password = "Fillim123" });

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, Forbidden);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.users WHERE \"UserName\" = 'mole'"));
    }

    [Fact]
    public async Task UsersManageAloneCannotPromoteAnotherUserOrThemselves()
    {
        await CreateAdministratorAsync("admin");
        var adminRole = await Database.ScalarAsync<Guid>("SELECT \"RoleId\" FROM identity.users WHERE \"UserName\" = 'admin'");
        var hrRole = await CreateRoleAsync("HR", Permissions.UsersManage);
        var hrId = await CreateUserAsync("hr", hrRole);
        var plainRole = await CreateRoleAsync("Teknik");
        var techId = await CreateUserAsync("tech", plainRole);
        var hr = await SignInAsync("hr");

        using var other = await UpdateUserAsync(hr, techId, body => With(body, "roleId", adminRole));
        using var self = await UpdateUserAsync(hr, hrId, body => With(body, "roleId", adminRole));

        await ProblemDetailsAssert.IsProblemAsync(other, HttpStatusCode.Forbidden, Forbidden);
        await ProblemDetailsAssert.IsProblemAsync(self, HttpStatusCode.Forbidden, Forbidden);
        Assert.Equal(plainRole, await Database.ScalarAsync<Guid>($"SELECT \"RoleId\" FROM identity.users WHERE \"Id\" = '{techId}'"));
        Assert.Equal(hrRole, await Database.ScalarAsync<Guid>($"SELECT \"RoleId\" FROM identity.users WHERE \"Id\" = '{hrId}'"));
    }

    [Fact]
    public async Task UsersManageAloneCannotResetAnAdministratorsPassword()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var hrRole = await CreateRoleAsync("HR", Permissions.UsersManage);
        await CreateUserAsync("hr", hrRole);
        var hr = await SignInAsync("hr");
        var admin = await SignInAsync("admin");

        using var response = await SendAsync(hr, HttpMethod.Post, $"/api/users/{adminId}/reset-password", new { newPassword = "Marre123" });

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, Forbidden);
        await GetJsonAsync(admin, "/api/auth/me"); // the administrator's session continues
        using var login = await IdentityTestData.LoginAsync(NewClient(), "admin", "Marre123");
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Theory]
    [InlineData("isActive")]
    [InlineData("canLogin")]
    [InlineData("fullName")]
    public async Task UsersManageAloneCannotChangeAMorePrivilegedAccount(string field)
    {
        var adminId = await CreateAdministratorAsync("admin");
        await CreateAdministratorAsync("admin2"); // so last-administrator protection isn't what stops it
        var hrRole = await CreateRoleAsync("HR", Permissions.UsersManage);
        await CreateUserAsync("hr", hrRole);
        var hr = await SignInAsync("hr");

        using var response = await UpdateUserAsync(hr, adminId, body => With(body, field, field == "fullName" ? "Tjetër" : false));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, Forbidden);
        Assert.True(await Database.ScalarAsync<bool>($"SELECT \"IsActive\" AND \"CanLogin\" AND \"FullName\" = 'admin' FROM identity.users WHERE \"Id\" = '{adminId}'"));
    }

    // ---- Confirmed scenario 2: Roles.Manage alone could grant itself anything --------------------

    [Fact]
    public async Task RolesManageAloneCannotAddAPermissionToItsOwnRole()
    {
        await CreateAdministratorAsync("admin");
        var managerRole = await CreateRoleAsync("Rolet", Permissions.RolesManage);
        await CreateUserAsync("manager", managerRole);
        var manager = await SignInAsync("manager");

        using var response = await SetRolePermissionsAsync(manager, managerRole, Permissions.RolesManage, Permissions.UsersManage);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, Forbidden);
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.role_permissions WHERE \"RoleId\" = '{managerRole}'"));
        Assert.DoesNotContain(Permissions.UsersManage, (await GetJsonAsync(manager, "/api/auth/me")).GetProperty("permissions").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task RolesManageCannotCreateOrWidenARoleBeyondItsOwnPermissions()
    {
        await CreateAdministratorAsync("admin");
        var managerRole = await CreateRoleAsync("Rolet", Permissions.RolesManage, Permissions.OrdersView);
        await CreateUserAsync("manager", managerRole);
        var otherRole = await CreateRoleAsync("Porositë", Permissions.OrdersView);
        var manager = await SignInAsync("manager");

        using var create = await SendAsync(manager, HttpMethod.Post, "/api/roles", new { name = "Fatura", permissions = new[] { Permissions.OrdersView, Permissions.InvoicesView } });
        using var widen = await SetRolePermissionsAsync(manager, otherRole, Permissions.OrdersView, Permissions.InvoicesView);

        await ProblemDetailsAssert.IsProblemAsync(create, HttpStatusCode.Forbidden, Forbidden);
        await ProblemDetailsAssert.IsProblemAsync(widen, HttpStatusCode.Forbidden, Forbidden);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.roles WHERE \"Name\" = 'Fatura'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.role_permissions WHERE \"RoleId\" = '{otherRole}'"));
    }

    [Fact]
    public async Task RolesManageCannotEditOrDeleteAMorePrivilegedRole()
    {
        await CreateAdministratorAsync("admin");
        var managerRole = await CreateRoleAsync("Rolet", Permissions.RolesManage);
        await CreateUserAsync("manager", managerRole);
        var richerRole = await CreateRoleAsync("Financa", Permissions.InvoicesView, Permissions.PaymentsView);
        var manager = await SignInAsync("manager");

        // Even removing permissions is a change to a role the caller doesn't fully hold.
        using var narrow = await SetRolePermissionsAsync(manager, richerRole);
        using var delete = await SendAsync(manager, HttpMethod.Delete, $"/api/roles/{richerRole}");

        await ProblemDetailsAssert.IsProblemAsync(narrow, HttpStatusCode.Forbidden, Forbidden);
        await ProblemDetailsAssert.IsProblemAsync(delete, HttpStatusCode.Forbidden, Forbidden);
        Assert.Equal(2L, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.role_permissions WHERE \"RoleId\" = '{richerRole}'"));
    }

    // ---- Legitimate delegated administration ------------------------------------------------------

    [Fact]
    public async Task DelegatedAdministrationWithinTheCallersPermissionsWorks()
    {
        await CreateAdministratorAsync("admin");
        var deputyRole = await CreateRoleAsync("Zëvendës", Permissions.UsersManage, Permissions.RolesManage, Permissions.OrdersView, Permissions.OrdersCreate);
        await CreateUserAsync("deputy", deputyRole);
        var deputy = await SignInAsync("deputy");

        using var create = await SendAsync(deputy, HttpMethod.Post, "/api/roles", new { name = "Recepsion", permissions = new[] { Permissions.OrdersView } });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var roleId = (await JsonAsync(create)).GetProperty("id").GetGuid();

        using var widen = await SetRolePermissionsAsync(deputy, roleId, Permissions.OrdersView, Permissions.OrdersCreate);
        Assert.Equal(HttpStatusCode.OK, widen.StatusCode);

        using var user = await SendAsync(deputy, HttpMethod.Post, "/api/users", new { userName = "recepsion", fullName = "Recepsion", roleId, canLogin = true, password = "Fillim123" });
        Assert.Equal(HttpStatusCode.Created, user.StatusCode);
        var userId = (await JsonAsync(user)).GetProperty("id").GetGuid();

        using var deactivate = await UpdateUserAsync(deputy, userId, body => With(body, "isActive", false));
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        using var reset = await SendAsync(deputy, HttpMethod.Post, $"/api/users/{userId}/reset-password", new { newPassword = "Riprove123" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        // The deputy may also narrow its own role (giving up permissions is never an escalation).
        using var selfNarrow = await SetRolePermissionsAsync(deputy, deputyRole, Permissions.UsersManage, Permissions.RolesManage, Permissions.OrdersView);
        Assert.Equal(HttpStatusCode.OK, selfNarrow.StatusCode);
    }

    [Fact]
    public async Task AnAdministratorWithEveryPermissionKeepsEveryCapability()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var create = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "Gjithçka", permissions = Permissions.All });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var roleId = (await JsonAsync(create)).GetProperty("id").GetGuid();

        using var user = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "admin2", fullName = "Admin 2", roleId, canLogin = true, password = "Fillim123" });
        Assert.Equal(HttpStatusCode.Created, user.StatusCode);
        var userId = (await JsonAsync(user)).GetProperty("id").GetGuid();

        using var reset = await SendAsync(admin, HttpMethod.Post, $"/api/users/{userId}/reset-password", new { newPassword = "Riprove123" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
    }

    // ---- Concurrency: the check and the change are serialized with role changes -------------------

    [Fact]
    public async Task ARoleCreatedWhileTheCallersPermissionIsRemovedIsSerialized()
    {
        await CreateAdministratorAsync("admin");
        var deputyRole = await CreateRoleAsync("Zëvendës", Permissions.RolesManage, Permissions.InvoicesView);
        await CreateUserAsync("deputy", deputyRole);
        var deputy = await SignInAsync("deputy");
        var admin = await SignInAsync("admin");

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using (var restore = await SetRolePermissionsAsync(admin, deputyRole, Permissions.RolesManage, Permissions.InvoicesView))
            {
                Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
            }

            var removalBody = await RoleBodyAsync(admin, deputyRole, Permissions.RolesManage);
            var name = "Fatura " + attempt;
            var responses = await Task.WhenAll(
                SendAsync(deputy, HttpMethod.Post, "/api/roles", new { name, permissions = new[] { Permissions.InvoicesView } }),
                SendAsync(admin, HttpMethod.Put, $"/api/roles/{deputyRole}", removalBody));
            using var create = responses[0];
            using var removal = responses[1];

            Assert.Equal(HttpStatusCode.OK, removal.StatusCode);
            var createdId = await Database.ScalarAsync<long?>($"SELECT max(\"Id\") FROM audit.entries WHERE \"Action\" = 'role.created' AND \"Changes\"->>'name' = '{name}'");
            var removedId = await Database.ScalarAsync<long>($"SELECT max(\"Id\") FROM audit.entries WHERE \"Action\" = 'role.updated' AND \"EntityId\" = '{deputyRole}'");
            if (create.StatusCode == HttpStatusCode.Created)
            {
                // Allowed only because it committed before the removal (audit ids follow commit order under the lock).
                Assert.NotNull(createdId);
                Assert.True(createdId < removedId);
            }
            else
            {
                await ProblemDetailsAssert.IsProblemAsync(create, HttpStatusCode.Forbidden, Forbidden);
                Assert.Null(createdId);
                Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.roles WHERE \"Name\" = '{name}'"));
            }
        }
    }

    private static Dictionary<string, object?> With(Dictionary<string, object?> body, string field, object? value)
    {
        body[field] = value;
        return body;
    }

    private static async Task<object> RoleBodyAsync(HttpClient client, Guid roleId, params string[] permissions)
    {
        var current = await GetJsonAsync(client, $"/api/roles/{roleId}");
        return new { name = current.GetProperty("name").GetString(), permissions, version = current.GetProperty("version").GetUInt32() };
    }
}
