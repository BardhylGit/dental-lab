using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// An isolated database inside the shared test container, owned by the application user and
/// dropped on dispose. Each test class gets its own, so classes can't interfere with each other.
/// </summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly PostgresServerFixture _server;

    internal TestDatabase(PostgresServerFixture server, string name, string connectionString)
    {
        _server = server;
        Name = name;
        ConnectionString = connectionString;
    }

    public string Name { get; }

    /// <summary>Connection string of the application user for this database.</summary>
    public string ConnectionString { get; }

    /// <summary>Applies all real EF Core migrations, as the explicit deployment step does.</summary>
    public async Task MigrateAsync()
    {
        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    /// <summary>A <see cref="DentalLabDbContext"/> configured exactly like the application's.</summary>
    public DentalLabDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<DentalLabDbContext>()
            .UseNpgsql(ConnectionString, PersistenceServiceCollectionExtensions.ConfigureNpgsql)
            .Options);

    public async Task<T?> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearPool(new NpgsqlConnection(ConnectionString));
        await _server.DropDatabaseAsync(Name);
    }
}
