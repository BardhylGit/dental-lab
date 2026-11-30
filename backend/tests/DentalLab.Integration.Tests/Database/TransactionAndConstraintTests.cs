using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Constraints and transaction rollback through the application's <see cref="DentalLabDbContext"/>,
/// connected as the application user, against real PostgreSQL.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class TransactionAndConstraintTests : IAsyncLifetime
{
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";
    private const string NotNullViolation = "23502";

    private readonly PostgresServerFixture _server;
    private TestDatabase? _database;

    public TransactionAndConstraintTests(PostgresServerFixture server)
    {
        _server = server;
    }

    private TestDatabase Database => _database ?? throw new InvalidOperationException("Not initialized.");

    public async Task InitializeAsync()
    {
        _database = await _server.CreateDatabaseAsync();
        await _database.MigrateAsync();
        await _database.ExecuteAsync(ProbeTable.CreateSql);
    }

    public async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    [Fact]
    public async Task RolledBackTransactionLeavesNoData()
    {
        await using (var context = Database.CreateContext())
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await InsertAsync(context, "ROLLBACK-1", 5.00m);
            await InsertAsync(context, "ROLLBACK-2", 6.00m);
            await transaction.RollbackAsync();
        }

        Assert.Equal(0L, await CountAsync("ROLLBACK-%"));
    }

    [Fact]
    public async Task TransactionIsAtomicWhenAStatementFails()
    {
        await using (var context = Database.CreateContext())
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await InsertAsync(context, "ATOMIC-1", 1.00m);
            await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(context, "ATOMIC-2", -1.00m));
            // Disposing without commit rolls back the whole unit of work.
        }

        Assert.Equal(0L, await CountAsync("ATOMIC-%"));
    }

    [Fact]
    public async Task CommittedTransactionPersists()
    {
        await using (var context = Database.CreateContext())
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await InsertAsync(context, "COMMIT-1", 2.00m);
            await transaction.CommitAsync();
        }

        Assert.Equal(1L, await CountAsync("COMMIT-%"));
    }

    [Fact]
    public async Task CheckConstraintIsEnforced()
    {
        await using var context = Database.CreateContext();

        var exception = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(context, "NEGATIVE", -0.01m));

        Assert.Equal(CheckViolation, exception.SqlState);
    }

    [Fact]
    public async Task UniqueConstraintIsEnforced()
    {
        await using var context = Database.CreateContext();
        await InsertAsync(context, "UNIQUE", 1.00m);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(context, "UNIQUE", 2.00m));

        Assert.Equal(UniqueViolation, exception.SqlState);
    }

    [Fact]
    public async Task NotNullConstraintIsEnforced()
    {
        await using var context = Database.CreateContext();

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => context.Database.ExecuteSqlRawAsync("INSERT INTO t03_probe.probe (code, amount, created_at) VALUES ('NULL', NULL, now())"));

        Assert.Equal(NotNullViolation, exception.SqlState);
    }

    [Fact]
    public async Task MoneyKeepsExactDecimalValues()
    {
        await using var context = Database.CreateContext();
        await InsertAsync(context, "DECIMAL", 1234567890123456.78m);

        var stored = await Database.ScalarAsync<decimal>("SELECT amount FROM t03_probe.probe WHERE code = 'DECIMAL'");

        Assert.Equal(1234567890123456.78m, stored);
    }

    [Fact]
    public async Task NonUtcTimestampsAreRejected()
    {
        await using var context = Database.CreateContext();
        var localTime = new NpgsqlParameter("created", NpgsqlDbType.TimestampTz) { Value = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Local) };

        var exception = await Record.ExceptionAsync(() => context.Database.ExecuteSqlRawAsync(
            "INSERT INTO t03_probe.probe (code, amount, created_at) VALUES ('LOCAL', 1.00, @created)", localTime));

        Assert.NotNull(exception);
        Assert.Contains("UTC", exception.Message, StringComparison.Ordinal);
    }

    private static Task<int> InsertAsync(DentalLabDbContext context, string code, decimal amount) =>
        context.Database.ExecuteSqlAsync($"INSERT INTO t03_probe.probe (code, amount, created_at) VALUES ({code}, {amount}, {DateTime.UtcNow})");

    private Task<long> CountAsync(string codePattern) =>
        Database.ScalarAsync<long>($"SELECT count(*) FROM t03_probe.probe WHERE code LIKE '{codePattern}'");
}
