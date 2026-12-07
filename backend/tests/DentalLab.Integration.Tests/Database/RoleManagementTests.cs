using System.Net;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>Role management and the permission catalog (T07) against real PostgreSQL.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class RoleManagementTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private static readonly string[] UnknownPermission = ["Orders.Fly"];
    private static readonly string[] WrongCasePermission = ["orders.view"];

    [Fact]
    public async Task PermissionCatalogListsEveryPermissionInCatalogOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        var catalog = await GetJsonAsync(admin, "/api/permissions");

        Assert.Equal(Permissions.All, catalog.EnumerateArray().Select(permission => permission.GetProperty("code").GetString()!).ToList());
        Assert.Equal("Users", catalog.EnumerateArray().Single(permission => permission.GetProperty("code").GetString() == Permissions.UsersManage).GetProperty("group").GetString());
        Assert.Equal((long)Permissions.All.Count, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.permissions"));
    }

    [Fact]
    public async Task RoleIsCreatedReadUpdatedAndDeleted()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var created = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = " Teknik ", description = "Punë laboratori", permissions = new[] { Permissions.OrdersView, Permissions.CustomersView } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var role = await JsonAsync(created);
        var id = role.GetProperty("id").GetGuid();
        Assert.Equal("Teknik", role.GetProperty("name").GetString());
        Assert.Equal([Permissions.CustomersView, Permissions.OrdersView], role.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()!).ToArray());
        Assert.Equal($"/api/roles/{id}", created.Headers.Location?.AbsolutePath);

        using var updated = await SendAsync(admin, HttpMethod.Put, $"/api/roles/{id}", new { name = "Teknik i lartë", description = (string?)null, permissions = new[] { Permissions.OrdersView, Permissions.OrdersEdit }, version = role.GetProperty("version").GetUInt32() });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var read = await GetJsonAsync(admin, $"/api/roles/{id}");
        Assert.Equal("Teknik i lartë", read.GetProperty("name").GetString());
        Assert.Equal([Permissions.OrdersView, Permissions.OrdersEdit], read.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()!).ToArray());

        var list = await GetJsonAsync(admin, "/api/roles");
        Assert.Contains(list.EnumerateArray(), summary => summary.GetProperty("id").GetGuid() == id && summary.GetProperty("permissionCount").GetInt32() == 2 && summary.GetProperty("userCount").GetInt32() == 0);

        using var deleted = await SendAsync(admin, HttpMethod.Delete, $"/api/roles/{id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var gone = await GetAsync(admin, $"/api/roles/{id}");
        await ProblemDetailsAssert.IsProblemAsync(gone, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task UnknownAndDuplicatePermissionsAreRejected()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var unknown = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "A", permissions = UnknownPermission });
        using var wrongCase = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "B", permissions = WrongCasePermission });
        using var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "C", permissions = new[] { Permissions.OrdersView, Permissions.OrdersView } });
        using var missing = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "D" });
        using var noName = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = " ", permissions = Array.Empty<string>() });

        foreach (var response in new[] { unknown, wrongCase, duplicate, missing })
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("permissions", out _), problem.GetProperty("errors").GetRawText());
        }

        var nameProblem = await ProblemDetailsAssert.IsProblemAsync(noName, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(nameProblem.GetProperty("errors").TryGetProperty("name", out _));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM identity.roles"));
    }

    [Fact]
    public async Task RoleNamesAreUniqueIgnoringCase()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        using var first = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "Recepsion", permissions = Array.Empty<string>() });
        using var other = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "Tjetër", permissions = Array.Empty<string>() });
        var otherRole = await JsonAsync(other);

        using var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "RECEPSION", permissions = Array.Empty<string>() });
        using var renamed = await SendAsync(admin, HttpMethod.Put, $"/api/roles/{otherRole.GetProperty("id").GetGuid()}", new { name = "recepsion", permissions = Array.Empty<string>(), version = otherRole.GetProperty("version").GetUInt32() });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "role_name_taken");
        await ProblemDetailsAssert.IsProblemAsync(renamed, HttpStatusCode.Conflict, "role_name_taken");
    }

    [Fact]
    public async Task StaleVersionIsAConcurrencyConflict()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        using var created = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "Teknik", permissions = new[] { Permissions.OrdersView } });
        var role = await JsonAsync(created);
        var id = role.GetProperty("id").GetGuid();
        var staleVersion = role.GetProperty("version").GetUInt32();

        using var first = await SendAsync(admin, HttpMethod.Put, $"/api/roles/{id}", new { name = "Teknik 1", permissions = new[] { Permissions.OrdersView }, version = staleVersion });
        using var second = await SendAsync(admin, HttpMethod.Put, $"/api/roles/{id}", new { name = "Teknik 2", permissions = new[] { Permissions.OrdersEdit }, version = staleVersion });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await ProblemDetailsAssert.IsProblemAsync(second, HttpStatusCode.Conflict, "concurrency_conflict");
        var read = await GetJsonAsync(admin, $"/api/roles/{id}");
        Assert.Equal("Teknik 1", read.GetProperty("name").GetString());
        Assert.Equal([Permissions.OrdersView], read.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()!).ToArray());
    }

    [Fact]
    public async Task RoleWithUsersCannotBeDeleted()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var roleId = await CreateRoleAsync("Teknik", Permissions.OrdersView);
        await CreateUserAsync("ana", roleId);

        using var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/roles/{roleId}");
        using var unknown = await SendAsync(admin, HttpMethod.Delete, $"/api/roles/{Guid.NewGuid()}");

        await ProblemDetailsAssert.IsProblemAsync(delete, HttpStatusCode.Conflict, "role_in_use");
        await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.NotFound, "not_found");
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM identity.roles WHERE \"Id\" = '{roleId}'"));
    }

    [Fact]
    public async Task UsersManageMayListRolesButNotChangeThem()
    {
        var roleId = await CreateRoleAsync("Personeli", Permissions.UsersManage);
        await CreateAdministratorAsync("admin");
        await CreateUserAsync("hr", roleId);
        var hr = await SignInAsync("hr");

        using var list = await GetAsync(hr, "/api/roles");
        using var read = await GetAsync(hr, $"/api/roles/{roleId}");
        using var catalog = await GetAsync(hr, "/api/permissions");
        using var create = await SendAsync(hr, HttpMethod.Post, "/api/roles", new { name = "X", permissions = Array.Empty<string>() });
        using var delete = await SendAsync(hr, HttpMethod.Delete, $"/api/roles/{roleId}");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        await ProblemDetailsAssert.IsProblemAsync(read, HttpStatusCode.Forbidden, "forbidden");
        await ProblemDetailsAssert.IsProblemAsync(catalog, HttpStatusCode.Forbidden, "forbidden");
        await ProblemDetailsAssert.IsProblemAsync(create, HttpStatusCode.Forbidden, "forbidden");
        await ProblemDetailsAssert.IsProblemAsync(delete, HttpStatusCode.Forbidden, "forbidden");
    }
}
