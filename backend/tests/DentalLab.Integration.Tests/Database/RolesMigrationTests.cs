using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The T07 migration (<c>AddRolesAndPermissions</c>) upgrades a T06 database: users that already
/// exist (only the bootstrap administrator can) keep working as administrators.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class RolesMigrationTests(PostgresServerFixture server)
{
    private const string PreviousMigration = "20261203023500_AddIdentityUsers";

    [Fact]
    public async Task ExistingUsersBecomeAdministratorsWithEveryPermission()
    {
        await using var database = await server.CreateDatabaseAsync();
        await MigrateToAsync(database, PreviousMigration);
        await database.ExecuteAsync(
            """
            INSERT INTO identity.users ("Id", "UserName", "NormalizedUserName", "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
            VALUES (gen_random_uuid(), 'admin', 'ADMIN', false, false, false, true, 0)
            """);

        await database.MigrateAsync();

        Assert.True(await database.ScalarAsync<bool>(
            """
            SELECT r."Name" = 'Administrator' AND u."FullName" = 'admin'
            FROM identity.users u JOIN identity.roles r ON r."Id" = u."RoleId"
            """));
        Assert.Equal((long)Permissions.All.Count, await database.ScalarAsync<long>("SELECT count(*) FROM identity.role_permissions"));
        Assert.Equal((long)Permissions.All.Count, await database.ScalarAsync<long>("SELECT count(*) FROM identity.permissions"));
        Assert.Equal(AdminBootstrapper.AdministratorRoleName, await database.ScalarAsync<string>("SELECT \"Name\" FROM identity.roles"));
    }

    [Fact]
    public async Task AnEmptyDatabaseGetsTheCatalogButNoRole()
    {
        await using var database = await server.CreateDatabaseAsync();

        await database.MigrateAsync();

        Assert.Equal(0L, await database.ScalarAsync<long>("SELECT count(*) FROM identity.roles"));
        Assert.Equal((long)Permissions.All.Count, await database.ScalarAsync<long>("SELECT count(*) FROM identity.permissions"));
        Assert.True(await database.ScalarAsync<bool>(
            """
            SELECT is_nullable = 'NO' FROM information_schema.columns
            WHERE table_schema = 'identity' AND table_name = 'users' AND column_name = 'RoleId'
            """));
    }

    [Fact]
    public async Task TheMigrationCanBeReverted()
    {
        await using var database = await server.CreateDatabaseAsync();
        await database.MigrateAsync();

        await MigrateToAsync(database, PreviousMigration);

        Assert.False(await database.ScalarAsync<bool>("SELECT to_regclass('identity.roles') IS NOT NULL"));
        Assert.False(await database.ScalarAsync<bool>("SELECT to_regclass('identity.permissions') IS NOT NULL"));
    }

    private static async Task MigrateToAsync(TestDatabase database, string migration)
    {
        await using var context = database.CreateContext();
        await context.GetService<IMigrator>().MigrateAsync(migration);
    }
}
