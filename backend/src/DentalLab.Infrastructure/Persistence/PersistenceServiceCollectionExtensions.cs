using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace DentalLab.Infrastructure.Persistence;

/// <summary>Registers the DbContext with PostgreSQL.</summary>
public static class PersistenceServiceCollectionExtensions
{
    /// <summary>Connection string name, i.e. configuration key <c>ConnectionStrings:DentalLab</c>.</summary>
    public const string ConnectionStringName = "DentalLab";

    /// <summary>
    /// Registers <see cref="DentalLabDbContext"/> with the application user's connection string
    /// (D029). Nothing here creates or migrates the database.
    /// </summary>
    public static IServiceCollection AddDentalLabPersistence(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<DentalLabDbContext>(options => options.UseNpgsql(connectionString, ConfigureNpgsql));
        return services;
    }

    /// <summary>Npgsql settings shared by the application, the design-time factory and the tests.</summary>
    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql)
    {
        ArgumentNullException.ThrowIfNull(npgsql);

        npgsql.MigrationsHistoryTable(HistoryRepository.DefaultTableName, DbSchemas.Migrations);
    }
}
