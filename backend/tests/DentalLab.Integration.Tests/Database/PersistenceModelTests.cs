using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.Conventions;

namespace DentalLab.Integration.Tests.Database;

/// <summary>Model-level checks that need no database server.</summary>
public sealed class PersistenceModelTests
{
    [Fact]
    public void MigrationsAreInSyncWithTheModel()
    {
        using var context = new DentalLabDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
        Assert.NotEmpty(context.Database.GetMigrations());
    }

    [Fact]
    public void MigrationsHistoryLivesInTheMigrationsSchema()
    {
        using var context = new DentalLabDbContextFactory().CreateDbContext([]);

        var createScript = context.GetService<IHistoryRepository>().GetCreateScript();

        Assert.Contains("migrations.\"__EFMigrationsHistory\"", createScript, StringComparison.Ordinal);
    }

    [Fact]
    public void RowVersionConventionMapsToXmin()
    {
        // The concurrency-token convention later entities use: uint Version + IsRowVersion() → xmin.
        var modelBuilder = new ModelBuilder(NpgsqlConventionSetBuilder.Build());
        modelBuilder.Entity<VersionedRow>(entity =>
        {
            entity.ToTable("versioned_row", DbSchemas.Orders);
            entity.Property(row => row.Version).IsRowVersion();
        });

        using var context = new DentalLabDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IModelRuntimeInitializer>().Initialize(modelBuilder.FinalizeModel(), designTime: true);
        var property = model.FindEntityType(typeof(VersionedRow))!.FindProperty(nameof(VersionedRow.Version))!;

        Assert.Equal("xmin", property.GetColumnName());
        Assert.Equal("xid", property.GetColumnType());
        Assert.True(property.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, property.ValueGenerated);
    }

    private sealed class VersionedRow
    {
        public int Id { get; set; }

        public uint Version { get; set; }
    }
}
