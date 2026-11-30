using Npgsql;
using Testcontainers.PostgreSql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// One disposable PostgreSQL 17 container shared by all database test classes (D032).
/// Like production (D029), tests connect as a non-superuser application user <c>dentallab</c>
/// that owns its databases; each test class gets its own database (<see cref="CreateDatabaseAsync"/>).
/// Connection details come only from the container, so tests can never reach a developer's
/// PostgreSQL installation, and no credentials need to be configured.
/// </summary>
public sealed class PostgresServerFixture : IAsyncLifetime
{
    public const string ApplicationUser = "dentallab";

    private const string ContainerImage = "postgres:17-alpine";

    private readonly string _applicationPassword = Guid.NewGuid().ToString("N");
    private PostgreSqlContainer? _container;

    private PostgreSqlContainer Container =>
        _container ?? throw new InvalidOperationException("The PostgreSQL container has not been started.");

    /// <summary>Host and port of the container, for checks that tests stay inside it.</summary>
    public (string Host, int Port) Endpoint => (Container.Hostname, Container.GetMappedPublicPort(PostgreSqlBuilder.PostgreSqlPort));

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder(ContainerImage).Build();
            await _container.StartAsync();
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                "PostgreSQL integration tests need Docker: Testcontainers could not start a PostgreSQL 17 container. "
                + "Start Docker and run the tests again (see backend/database/README.md).",
                exception);
        }

        await ExecuteAsSuperuserAsync(
            $"CREATE ROLE {ApplicationUser} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD '{_applicationPassword}'");
    }

    /// <summary>Creates a new, empty database owned by the application user.</summary>
    public async Task<TestDatabase> CreateDatabaseAsync()
    {
        var name = "dentallab_test_" + Guid.NewGuid().ToString("N");
        await ExecuteAsSuperuserAsync($"CREATE DATABASE \"{name}\" OWNER {ApplicationUser}");
        return new TestDatabase(this, name, ApplicationConnectionString(name));
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    internal async Task DropDatabaseAsync(string name)
    {
        await ExecuteAsSuperuserAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
    }

    private string ApplicationConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(Container.GetConnectionString())
        {
            Database = database,
            Username = ApplicationUser,
            Password = _applicationPassword,
        }.ConnectionString;

    private async Task ExecuteAsSuperuserAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Container.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>Test classes in this collection share one <see cref="PostgresServerFixture"/>.</summary>
[CollectionDefinition(Name)]
public sealed class PostgresTestGroup : ICollectionFixture<PostgresServerFixture>
{
    public const string Name = "PostgreSQL";
}
