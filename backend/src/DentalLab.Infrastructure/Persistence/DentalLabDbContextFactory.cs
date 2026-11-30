using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DentalLab.Infrastructure.Persistence;

/// <summary>
/// Design-time factory used by <c>dotnet ef</c> (migrations add, script, bundle).
/// </summary>
/// <remarks>
/// It never reads application configuration or secrets. The placeholder connection string only
/// selects the provider; commands that touch a database must pass the connection
/// explicitly with <c>--connection</c> (see database/README.md).
/// </remarks>
public sealed class DentalLabDbContextFactory : IDesignTimeDbContextFactory<DentalLabDbContext>
{
    private const string PlaceholderConnectionString = "Host=localhost;Database=dentallab_design_time_placeholder";

    public DentalLabDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<DentalLabDbContext>()
            .UseNpgsql(PlaceholderConnectionString, PersistenceServiceCollectionExtensions.ConfigureNpgsql)
            .Options;

        return new DentalLabDbContext(options);
    }
}
