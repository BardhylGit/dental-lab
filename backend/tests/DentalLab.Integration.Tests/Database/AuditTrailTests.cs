using System.Net;
using System.Text.Json;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Identity;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The audit trail (T09): coverage of the security-relevant changes, actor, entity, time and
/// correlation id, no secrets, atomicity with the change, the append-only database protection and
/// the read-only, permission-protected <c>GET /api/audit</c>.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class AuditTrailTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    [Fact]
    public async Task RoleChangesAreAuditedWithActorEntityTimeAndCorrelationId()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var before = DateTime.UtcNow.AddMinutes(-1);

        using var create = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "Teknik", permissions = new[] { Permissions.OrdersView } });
        var roleId = (await JsonAsync(create)).GetProperty("id").GetGuid();
        using var update = await SetRolePermissionsAsync(admin, roleId, Permissions.OrdersView, Permissions.OrdersCreate);
        using var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/roles/{roleId}");

        var entries = await EntriesAsync(admin, $"entityType=role&entityId={roleId}");
        Assert.Equal(["role.deleted", "role.updated", "role.created"], entries.Select(entry => entry.GetProperty("action").GetString()));
        Assert.All(entries, entry =>
        {
            Assert.Equal(adminId, entry.GetProperty("actorUserId").GetGuid());
            Assert.Equal("admin", entry.GetProperty("actorUserName").GetString());
            Assert.True(entry.GetProperty("occurredAt").GetDateTime().ToUniversalTime() >= before);
        });
        Assert.Equal(CorrelationId(create), entries[2].GetProperty("correlationId").GetString());
        Assert.Equal(CorrelationId(delete), entries[0].GetProperty("correlationId").GetString());

        var changes = Changes(entries[1]);
        Assert.Equal([Permissions.OrdersCreate], changes.GetProperty("permissionsAdded").EnumerateArray().Select(item => item.GetString()));
        Assert.Empty(changes.GetProperty("permissionsRemoved").EnumerateArray());
    }

    [Fact]
    public async Task UserChangesAreAuditedWithoutPersonalValuesOrSecrets()
    {
        await CreateAdministratorAsync("admin");
        var plainRole = await CreateRoleAsync("Teknik", Permissions.OrdersView);
        var otherRole = await CreateRoleAsync("Recepsion", Permissions.OrdersCreate);
        var admin = await SignInAsync("admin");

        using var create = await SendAsync(admin, HttpMethod.Post, "/api/users", new { userName = "tech", fullName = "Arben Teknik", email = "arben@lab.test", roleId = plainRole, canLogin = true, password = "Fillim123" });
        var userId = (await JsonAsync(create)).GetProperty("id").GetGuid();
        using var update = await UpdateUserAsync(admin, userId, body =>
        {
            body["roleId"] = otherRole;
            body["isActive"] = false;
            body["canLogin"] = false;
            body["fullName"] = "Arben Tjetër";
            body["email"] = "tjeter@lab.test";
            return body;
        });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using var reset = await SendAsync(admin, HttpMethod.Post, $"/api/users/{userId}/reset-password", new { newPassword = "Riprove123" });
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        var entries = await EntriesAsync(admin, $"entityType=user&entityId={userId}");
        Assert.Equal(["user.password_reset", "user.updated", "user.created"], entries.Select(entry => entry.GetProperty("action").GetString()));

        var updated = Changes(entries[1]);
        Assert.Equal(plainRole, updated.GetProperty("role").GetProperty("from").GetProperty("id").GetGuid());
        Assert.Equal("Recepsion", updated.GetProperty("role").GetProperty("to").GetProperty("name").GetString());
        Assert.False(updated.GetProperty("isActive").GetProperty("to").GetBoolean());
        Assert.False(updated.GetProperty("canLogin").GetProperty("to").GetBoolean());
        Assert.True(updated.GetProperty("fullNameChanged").GetBoolean());
        Assert.True(updated.GetProperty("emailChanged").GetBoolean());

        // Nothing secret or personal beyond what is necessary anywhere in the trail.
        var trail = await WholeTrailAsync();
        var hash = await Database.ScalarAsync<string>($"SELECT \"PasswordHash\" FROM identity.users WHERE \"Id\" = '{userId}'");
        var stamp = await Database.ScalarAsync<string>($"SELECT \"SecurityStamp\" FROM identity.users WHERE \"Id\" = '{userId}'");
        foreach (var forbidden in new[] { "Fillim123", "Riprove123", Password, hash!, stamp!, "Arben", "lab.test" })
        {
            Assert.DoesNotContain(forbidden, trail, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("password\"", trail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthenticationEventsAreAuditedWithoutTheTypedText()
    {
        var adminId = await CreateAdministratorAsync("admin");

        using (var wrong = await IdentityTestData.LoginAsync(NewClient(), "admin", "gabim-123"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using (var unknown = await IdentityTestData.LoginAsync(NewClient(), "Sekret-i-shtypur-gabim", "gabim-456"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        }

        var admin = await SignInAsync("admin");
        using (var change = await SendAsync(admin, HttpMethod.Post, "/api/auth/change-password", new { currentPassword = Password, newPassword = "IRi-12345" }))
        {
            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        }

        var entries = await EntriesAsync(admin, "entityType=user");
        using (var logout = await SendAsync(admin, HttpMethod.Post, "/api/auth/logout"))
        {
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        }

        Assert.Equal(["auth.password_changed", "auth.login_succeeded", "auth.login_failed", "auth.login_failed"], entries.Select(entry => entry.GetProperty("action").GetString()));
        Assert.Equal(adminId, entries[1].GetProperty("actorUserId").GetGuid());
        Assert.Equal("unknown_user", Changes(entries[2]).GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, entries[2].GetProperty("entityId").ValueKind);
        Assert.Equal(JsonValueKind.Null, entries[2].GetProperty("actorUserId").ValueKind);
        Assert.Equal("invalid_credentials", Changes(entries[3]).GetProperty("reason").GetString());
        Assert.Equal(adminId.ToString(), entries[3].GetProperty("entityId").GetString());

        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'auth.logout' AND \"ActorUserId\" = '{adminId}'"));
        var trail = await WholeTrailAsync();
        foreach (var forbidden in new[] { "gabim-123", "gabim-456", "Sekret-i-shtypur-gabim", "IRi-12345", Password })
        {
            Assert.DoesNotContain(forbidden, trail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RejectedChangesLeaveNoAuditEntry()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var hrRole = await CreateRoleAsync("HR", Permissions.UsersManage);
        await CreateUserAsync("hr", hrRole);
        var admin = await SignInAsync("admin");
        var hr = await SignInAsync("hr");
        var countBefore = await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" NOT LIKE 'auth.%'");

        // 409 last_administrator: the change was applied, counted, then rolled back with its entry.
        using var lastAdmin = await UpdateUserAsync(admin, adminId, body =>
        {
            body["isActive"] = false;
            return body;
        });
        await ProblemDetailsAssert.IsProblemAsync(lastAdmin, HttpStatusCode.Conflict, "last_administrator");

        // 409 concurrency_conflict: stale version.
        using var stale = await UpdateUserAsync(admin, adminId, body =>
        {
            body["fullName"] = "Tjetër";
            body["version"] = 1u;
            return body;
        });
        await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");

        // 403 permission_delegation_forbidden and 400 validation_failed.
        using var forbidden = await SendAsync(hr, HttpMethod.Post, $"/api/users/{adminId}/reset-password", new { newPassword = "Marre123" });
        await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "permission_delegation_forbidden");
        using var weak = await SendAsync(admin, HttpMethod.Post, $"/api/users/{adminId}/reset-password", new { newPassword = "123" });
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        Assert.Equal(countBefore, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" NOT LIKE 'auth.%'"));
    }

    [Theory]
    [InlineData("UPDATE audit.entries SET \"Action\" = 'x'")]
    [InlineData("DELETE FROM audit.entries")]
    [InlineData("TRUNCATE audit.entries")]
    public async Task TheDatabaseRejectsChangingOrDeletingAuditRows(string statement)
    {
        await CreateAdministratorAsync("admin");
        await SignInAsync("admin"); // writes auth.login_succeeded
        var count = await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries");
        Assert.True(count > 0);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(statement));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
        Assert.Equal(count, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'x'"));
    }

    [Fact]
    public async Task TheAuditTrailRequiresAuditViewAndHasNoWriteEndpoints()
    {
        await CreateAdministratorAsync("admin");
        var settingsRole = await CreateRoleAsync("Cilësime", Permissions.SettingsManage, Permissions.UsersManage, Permissions.RolesManage);
        await CreateUserAsync("almost", settingsRole);
        var almost = await SignInAsync("almost");
        var admin = await SignInAsync("admin");

        using var anonymous = await GetAsync(NewClient(), "/api/audit");
        await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        using var forbidden = await GetAsync(almost, "/api/audit");
        await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");

        var id = await Database.ScalarAsync<long>("SELECT max(\"Id\") FROM audit.entries");
        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
        {
            using var write = await SendAsync(admin, method, $"/api/audit/{id}", new { action = "x" });
            Assert.True(write.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"{method} returned {write.StatusCode}");
        }

        using var post = await SendAsync(admin, HttpMethod.Post, "/api/audit", new { action = "x" });
        Assert.True(post.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"POST returned {post.StatusCode}");
    }

    [Fact]
    public async Task TheAuditTrailIsFilteredAndPagedNewestFirst()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        for (var index = 0; index < 3; index++)
        {
            using var create = await SendAsync(admin, HttpMethod.Post, "/api/roles", new { name = "Roli " + index, permissions = Array.Empty<string>() });
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        }

        var page = await GetJsonAsync(admin, "/api/audit?action=role.created&pageSize=2&page=1");
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal("Roli 2", Changes(items[0]).GetProperty("name").GetString());

        var second = await GetJsonAsync(admin, "/api/audit?action=role.created&pageSize=2&page=2");
        Assert.Equal("Roli 0", Changes(second.GetProperty("items")[0]).GetProperty("name").GetString());

        var byActor = await GetJsonAsync(admin, $"/api/audit?actorUserId={adminId}&entityType=role");
        Assert.Equal(3, byActor.GetProperty("totalCount").GetInt32());

        var future = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"));
        var none = await GetJsonAsync(admin, $"/api/audit?from={future}");
        Assert.Equal(0, none.GetProperty("totalCount").GetInt32());

        using var invalid = await GetAsync(admin, $"/api/audit?from={future}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"))}");
        await ProblemDetailsAssert.IsProblemAsync(invalid, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task TheBootstrapAdministratorIsAuditedWithoutAnActor()
    {
        using (var scope = Factory.Services.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<AdminBootstrapper>().CreateAsync("bootstrap", "Fillim123");
            Assert.True(result.Succeeded);
        }

        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT "ActorUserId" IS NULL AND "Changes"->>'source' = 'bootstrap-admin' AND "Changes"->>'userName' = 'bootstrap'
            FROM audit.entries WHERE "Action" = 'user.created'
            """));
        Assert.DoesNotContain("Fillim123", await WholeTrailAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("newPassword")]
    [InlineData("passwordHash")]
    [InlineData("securityStamp")]
    [InlineData("token")]
    [InlineData("connectionString")]
    public void TheAuditWriterRefusesFieldsThatLookLikeSecrets(string field)
    {
        using var scope = Factory.Services.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<Infrastructure.Audit.AuditLog>();

        Assert.Throws<InvalidOperationException>(() =>
            audit.Add("user.updated", "user", null, new Dictionary<string, object?> { ["outer"] = new Dictionary<string, object?> { [field] = "x" } }));
    }

    private static async Task<List<JsonElement>> EntriesAsync(HttpClient client, string query) =>
        [.. (await GetJsonAsync(client, "/api/audit?pageSize=100&" + query)).GetProperty("items").EnumerateArray()];

    private async Task<string> WholeTrailAsync() =>
        await Database.ScalarAsync<string>("SELECT coalesce(string_agg(row_to_json(e)::text, E'\\n'), '') FROM audit.entries e") ?? string.Empty;

    private static JsonElement Changes(JsonElement entry) => JsonDocument.Parse(entry.GetProperty("changes").GetString()!).RootElement.Clone();

    private static string CorrelationId(HttpResponseMessage response) => response.Headers.GetValues("X-Correlation-ID").Single();
}
