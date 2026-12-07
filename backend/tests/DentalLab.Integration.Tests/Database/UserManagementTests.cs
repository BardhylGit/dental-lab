using System.Net;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>User (employee) management and the user lifecycle (T07) against real PostgreSQL.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class UserManagementTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    [Fact]
    public async Task UserWithApplicationAccessIsCreatedAndMustChangeTheInitialPassword()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik", Permissions.OrdersView);

        using var created = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "ana", fullName = "Ana Hoxha", email = "ana@lab.test", roleId, canLogin = true, password = "initial-secret" });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var user = await JsonAsync(created);
        Assert.Equal("ana", user.GetProperty("userName").GetString());
        Assert.Equal("Ana Hoxha", user.GetProperty("fullName").GetString());
        Assert.Equal(roleId, user.GetProperty("role").GetProperty("id").GetGuid());
        Assert.Equal("Teknik", user.GetProperty("role").GetProperty("name").GetString());
        Assert.True(user.GetProperty("isActive").GetBoolean());
        Assert.True(user.GetProperty("canLogin").GetBoolean());
        Assert.True(user.GetProperty("mustChangePassword").GetBoolean());
        AssertNoIdentityInternals(await created.Content.ReadAsStringAsync());

        var ana = await SignInAsync("ana", "initial-secret");
        var me = await GetJsonAsync(ana, "/api/auth/me");
        Assert.True(me.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal([Permissions.OrdersView], me.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()!).ToArray());
    }

    [Fact]
    public async Task EmployeeWithoutApplicationAccessHasNoPasswordAndCannotSignIn()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik");

        using var withPassword = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "x", fullName = "X", roleId, canLogin = false, password = "some-secret" });
        using var created = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "besa", fullName = "Besa Teknike", roleId, canLogin = false });

        var problem = await ProblemDetailsAssert.IsProblemAsync(withPassword, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty("password", out _));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var user = await JsonAsync(created);
        Assert.False(user.GetProperty("canLogin").GetBoolean());
        Assert.False(user.GetProperty("mustChangePassword").GetBoolean());
        Assert.True(await Database.ScalarAsync<bool>("SELECT \"PasswordHash\" IS NULL FROM identity.users WHERE \"NormalizedUserName\" = 'BESA'"));

        using var login = await IdentityTestData.LoginAsync(NewClient(), "besa", "anything-at-all");
        await ProblemDetailsAssert.IsProblemAsync(login, HttpStatusCode.Unauthorized, "invalid_credentials");
    }

    [Fact]
    public async Task CreateValidatesInputAndRejectsDuplicateUserNames()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik");

        using var noPassword = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "ana", fullName = "Ana", roleId, canLogin = true });
        using var shortPassword = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "ana", fullName = "Ana", roleId, canLogin = true, password = "12345" });
        using var unknownRole = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "ana", fullName = "Ana", roleId = Guid.NewGuid(), canLogin = false });
        using var noName = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "ana", fullName = "", roleId, canLogin = false });
        using var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "ADMIN", fullName = "Tjetër", roleId, canLogin = false });

        Assert.True((await ProblemDetailsAssert.IsProblemAsync(noPassword, HttpStatusCode.BadRequest, "validation_failed")).GetProperty("errors").TryGetProperty("password", out _));
        Assert.True((await ProblemDetailsAssert.IsProblemAsync(shortPassword, HttpStatusCode.BadRequest, "validation_failed")).GetProperty("errors").TryGetProperty("password", out _));
        Assert.True((await ProblemDetailsAssert.IsProblemAsync(unknownRole, HttpStatusCode.BadRequest, "validation_failed")).GetProperty("errors").TryGetProperty("roleId", out _));
        Assert.True((await ProblemDetailsAssert.IsProblemAsync(noName, HttpStatusCode.BadRequest, "validation_failed")).GetProperty("errors").TryGetProperty("fullName", out _));
        await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "user_name_taken");
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.users"));
    }

    [Fact]
    public async Task ListIsPagedOrderedAndFilteredOnTheServer()
    {
        var adminRole = await CreateRoleAsync("Admins", [.. Permissions.All]);
        var adminId = await CreateUserAsync("admin", adminRole, user => user.FullName = "Arben Admin");
        var roleId = await CreateRoleAsync("Teknik");
        await CreateUserAsync("drita", roleId, user => user.FullName = "Drita Krasniqi");
        await CreateUserAsync("besa", roleId, user => user.FullName = "Besa Lala");
        await CreateUserAsync("cen", roleId, user =>
        {
            user.FullName = "Cen 100%_";
            user.IsActive = false;
        });
        var admin = await SignInAsync("admin");

        var firstPage = await GetJsonAsync(admin, "/api/users?page=1&pageSize=2");
        var secondPage = await GetJsonAsync(admin, "/api/users?page=2&pageSize=2");
        var search = await GetJsonAsync(admin, "/api/users?search=KRAS");
        var literal = await GetJsonAsync(admin, "/api/users?search=100%25_");
        var inactive = await GetJsonAsync(admin, "/api/users?isActive=false");

        Assert.Equal(4, firstPage.GetProperty("totalCount").GetInt32());
        Assert.Equal(["admin", "besa"], firstPage.GetProperty("items").EnumerateArray().Select(user => user.GetProperty("userName").GetString()!).ToArray());
        Assert.Equal(["cen", "drita"], secondPage.GetProperty("items").EnumerateArray().Select(user => user.GetProperty("userName").GetString()!).ToArray());
        Assert.Equal(["drita"], search.GetProperty("items").EnumerateArray().Select(user => user.GetProperty("userName").GetString()!).ToArray());
        Assert.Equal(["cen"], literal.GetProperty("items").EnumerateArray().Select(user => user.GetProperty("userName").GetString()!).ToArray());
        Assert.Equal(["cen"], inactive.GetProperty("items").EnumerateArray().Select(user => user.GetProperty("userName").GetString()!).ToArray());
        Assert.Equal(adminId, firstPage.GetProperty("items")[0].GetProperty("id").GetGuid());
        AssertNoIdentityInternals(firstPage.GetRawText());

        using var tooLarge = await GetAsync(admin, "/api/users?pageSize=101");
        await ProblemDetailsAssert.IsProblemAsync(tooLarge, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task UpdateChangesTheUserAndAssignsTheSingleRole()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var technician = await CreateRoleAsync("Teknik", Permissions.OrdersView);
        var reception = await CreateRoleAsync("Recepsion", Permissions.CustomersView);
        var userId = await CreateUserAsync("ana", technician);

        using var updated = await UpdateUserAsync(admin, userId, body =>
        {
            body["fullName"] = "Ana Hoxha";
            body["email"] = "ana@lab.test";
            body["roleId"] = reception;
            return body;
        });

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var user = await JsonAsync(updated);
        Assert.Equal("Ana Hoxha", user.GetProperty("fullName").GetString());
        Assert.Equal("ana@lab.test", user.GetProperty("email").GetString());
        Assert.Equal(reception, user.GetProperty("role").GetProperty("id").GetGuid());
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.users WHERE \"Id\" = '{userId}' AND \"RoleId\" = '{reception}'"));

        var ana = await SignInAsync("ana");
        var me = await GetJsonAsync(ana, "/api/auth/me");
        Assert.Equal("Recepsion", me.GetProperty("role").GetProperty("name").GetString());
        Assert.Equal([Permissions.CustomersView], me.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()!).ToArray());
    }

    [Fact]
    public async Task StaleUserVersionIsAConcurrencyConflict()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik");
        var userId = await CreateUserAsync("ana", roleId);
        var stale = await GetJsonAsync(admin, $"/api/users/{userId}");

        using var first = await UpdateUserAsync(admin, userId, body =>
        {
            body["fullName"] = "Ana 1";
            return body;
        });
        using var second = await SendAsync(admin, HttpMethod.Put, $"/api/users/{userId}", new { fullName = "Ana 2", roleId, isActive = true, canLogin = true, version = stale.GetProperty("version").GetUInt32() });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await ProblemDetailsAssert.IsProblemAsync(second, HttpStatusCode.Conflict, "concurrency_conflict");
        Assert.Equal("Ana 1", (await GetJsonAsync(admin, $"/api/users/{userId}")).GetProperty("fullName").GetString());
    }

    [Fact]
    public async Task UnknownUserIsNotFound()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var read = await GetAsync(admin, $"/api/users/{Guid.NewGuid()}");
        using var reset = await SendAsync(admin, HttpMethod.Post, $"/api/users/{Guid.NewGuid()}/reset-password", new { newPassword = "new-secret" });

        await ProblemDetailsAssert.IsProblemAsync(read, HttpStatusCode.NotFound, "not_found");
        await ProblemDetailsAssert.IsProblemAsync(reset, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task AdministratorPasswordResetEndsSessionsAndRequiresAPasswordChange()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik");
        var userId = await CreateUserAsync("ana", roleId);
        var ana = await SignInAsync("ana");

        using var tooShort = await SendAsync(admin, HttpMethod.Post, $"/api/users/{userId}/reset-password", new { newPassword = "12345" });
        using var reset = await SendAsync(admin, HttpMethod.Post, $"/api/users/{userId}/reset-password", new { newPassword = "reset-secret" });
        using var oldSession = await GetAsync(ana, "/api/auth/me");

        Assert.True((await ProblemDetailsAssert.IsProblemAsync(tooShort, HttpStatusCode.BadRequest, "validation_failed")).GetProperty("errors").TryGetProperty("newPassword", out _));
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        await ProblemDetailsAssert.IsProblemAsync(oldSession, HttpStatusCode.Unauthorized, "unauthorized");

        using var oldPassword = await IdentityTestData.LoginAsync(NewClient(), "ana", Password);
        await ProblemDetailsAssert.IsProblemAsync(oldPassword, HttpStatusCode.Unauthorized, "invalid_credentials");
        var fresh = await SignInAsync("ana", "reset-secret");
        Assert.True((await GetJsonAsync(fresh, "/api/auth/me")).GetProperty("mustChangePassword").GetBoolean());
    }

    [Fact]
    public async Task ResetClearsALockout()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik");
        var userId = await CreateUserAsync("ana", roleId);
        await Database.ExecuteAsync($"UPDATE identity.users SET \"LockoutEnd\" = now() + interval '15 minutes', \"AccessFailedCount\" = 5 WHERE \"Id\" = '{userId}'");

        using var reset = await SendAsync(admin, HttpMethod.Post, $"/api/users/{userId}/reset-password", new { newPassword = "reset-secret" });

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        await SignInAsync("ana", "reset-secret");
    }

    private static void AssertNoIdentityInternals(string json)
    {
        foreach (var name in new[] { "passwordHash", "securityStamp", "concurrencyStamp", "normalizedUserName", "normalizedEmail", "lockoutEnd", "accessFailedCount", "phoneNumber", "twoFactorEnabled" })
        {
            Assert.DoesNotContain("\"" + name + "\"", json, StringComparison.OrdinalIgnoreCase);
        }
    }
}
