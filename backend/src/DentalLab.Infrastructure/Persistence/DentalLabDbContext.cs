using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Persistence;

/// <summary>
/// The single DbContext of the modular monolith (D021). Each module adds its entity
/// configurations (<see cref="IEntityTypeConfiguration{TEntity}"/>) in its own folder of this
/// project, mapped to its own schema (<see cref="DbSchemas"/>); they are picked up automatically.
/// </summary>
/// <remarks>
/// Conventions for entities added by later tasks:
/// <list type="bullet">
/// <item>Optimistic concurrency: a <c>uint Version</c> property configured with <c>IsRowVersion()</c>
/// maps to PostgreSQL's <c>xmin</c> system column (no extra column, no migration).</item>
/// <item>Timestamps are UTC <see cref="DateTime"/> values mapped to <c>timestamptz</c>; Npgsql rejects
/// non-UTC values. Business dates use <see cref="DateOnly"/> (<c>date</c>) in Europe/Tirane.</item>
/// <item>Money is <see cref="decimal"/> mapped to <c>numeric(18,2)</c>, never floating point (D007).</item>
/// </list>
/// The database schema is changed only by explicit migrations (D030), never at application startup.
/// <para>It derives from Identity's user-only context, so ASP.NET Core Identity's user tables live in
/// this one context (identity schema). There are no Identity role tables: the single application
/// role per user is the application's own <see cref="Role"/> (D026, T07).</para>
/// </remarks>
public sealed class DentalLabDbContext(DbContextOptions<DentalLabDbContext> options)
    : IdentityUserContext<ApplicationUser, Guid>(options)
{
    public DbSet<Role> Roles => Set<Role>();

    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();

    public DbSet<CatalogPermission> CatalogPermissions => Set<CatalogPermission>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(DentalLabDbContext).Assembly);
    }
}
