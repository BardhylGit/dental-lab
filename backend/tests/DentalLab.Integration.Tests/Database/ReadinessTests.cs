using System.Net;

namespace DentalLab.Integration.Tests.Database;

/// <summary>Readiness against real PostgreSQL: healthy when reachable, and it never creates or migrates.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class ReadinessTests
{
    private readonly PostgresServerFixture _server;

    public ReadinessTests(PostgresServerFixture server)
    {
        _server = server;
    }

    [Fact]
    public async Task ReadinessIsHealthyWhenPostgresIsReachableAndDoesNotMigrate()
    {
        await using var database = await _server.CreateDatabaseAsync();
        await using var factory = new TestApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();

        using var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
        using var live = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("Healthy", await ready.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.False(await database.ScalarAsync<bool>("""SELECT to_regclass('migrations."__EFMigrationsHistory"') IS NOT NULL"""));
    }
}
