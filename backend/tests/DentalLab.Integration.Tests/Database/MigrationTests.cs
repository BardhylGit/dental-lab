using System.Net;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

[Collection(PostgresTestGroup.Name)]
public sealed class MigrationTests
{
    private const string HistoryTableExistsSql = """SELECT to_regclass('migrations."__EFMigrationsHistory"') IS NOT NULL""";

    private const string ModuleSchemaCountSql = """
        SELECT count(*)::int FROM pg_catalog.pg_namespace
        WHERE nspname IN ('identity','settings','audit','customers','catalog','orders','documents','quotations','billing','inventory')
        """;

    private readonly PostgresServerFixture _server;

    public MigrationTests(PostgresServerFixture server)
    {
        _server = server;
    }

    [Fact]
    public async Task MigrationsApplyToAnEmptyDatabaseAsTheNonSuperuserApplicationUser()
    {
        await using var database = await _server.CreateDatabaseAsync();

        Assert.False(await database.ScalarAsync<bool>("SELECT rolsuper FROM pg_catalog.pg_roles WHERE rolname = current_user"));

        await database.MigrateAsync();

        await using var context = database.CreateContext();
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.True(await database.ScalarAsync<bool>(HistoryTableExistsSql));
        Assert.Equal(DbSchemas.Modules.Count, await database.ScalarAsync<int>(ModuleSchemaCountSql));

        var ownedByApplicationUser = await database.ScalarAsync<long>(
            """
            SELECT count(*) FROM pg_catalog.pg_namespace n
            JOIN pg_catalog.pg_roles r ON r.oid = n.nspowner
            WHERE n.nspname IN ('identity','settings','audit','customers','catalog','orders','documents','quotations','billing','inventory','migrations')
              AND r.rolname = 'dentallab'
            """);
        Assert.Equal(DbSchemas.Modules.Count + 1, ownedByApplicationUser);
    }

    [Fact]
    public async Task MigratingTwiceIsANoOp()
    {
        await using var database = await _server.CreateDatabaseAsync();

        await database.MigrateAsync();
        await database.MigrateAsync();

        await using var context = database.CreateContext();
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task ApplicationStartupDoesNotCreateOrMigrateTheDatabase()
    {
        await using var database = await _server.CreateDatabaseAsync();
        await using var factory = new TestApiFactory(database.ConnectionString);

        using var client = factory.CreateClient();
        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(await database.ScalarAsync<bool>(HistoryTableExistsSql));
        Assert.Equal(0, await database.ScalarAsync<int>(ModuleSchemaCountSql));
    }

    [Fact]
    public async Task TestDatabasesAreIsolatedFromEachOther()
    {
        await using var first = await _server.CreateDatabaseAsync();
        await using var second = await _server.CreateDatabaseAsync();

        await first.ExecuteAsync("CREATE TABLE public.isolation_probe (id int)");

        Assert.NotEqual(first.Name, second.Name);
        Assert.True(await first.ScalarAsync<bool>("SELECT to_regclass('public.isolation_probe') IS NOT NULL"));
        Assert.False(await second.ScalarAsync<bool>("SELECT to_regclass('public.isolation_probe') IS NOT NULL"));
    }

    [Fact]
    public async Task TestDatabasesLiveOnlyInTheTestContainer()
    {
        await using var database = await _server.CreateDatabaseAsync();

        var builder = new NpgsqlConnectionStringBuilder(database.ConnectionString);

        Assert.Equal(_server.Endpoint, (builder.Host!, builder.Port));
        Assert.Equal(database.Name, await database.ScalarAsync<string>("SELECT current_database()"));
    }
}
