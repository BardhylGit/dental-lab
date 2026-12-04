using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Integration.Tests.Database;

/// <summary>The Identity model in the single DbContext (no database server needed).</summary>
public sealed class IdentityModelTests
{
    [Fact]
    public void IdentityUserTablesLiveInTheIdentitySchema()
    {
        using var context = new DentalLabDbContextFactory().CreateDbContext([]);

        foreach (var (type, table) in new[]
        {
            (typeof(ApplicationUser), "users"),
            (typeof(IdentityUserClaim<Guid>), "user_claims"),
            (typeof(IdentityUserLogin<Guid>), "user_logins"),
            (typeof(IdentityUserToken<Guid>), "user_tokens"),
        })
        {
            var entity = context.Model.FindEntityType(type)!;
            Assert.Equal(DbSchemas.Identity, entity.GetSchema());
            Assert.Equal(table, entity.GetTableName());
        }
    }

    [Fact]
    public void ThereAreNoIdentityRoleTables()
    {
        // The single application role per user arrives in T07 (D026), not as Identity roles.
        using var context = new DentalLabDbContextFactory().CreateDbContext([]);

        Assert.DoesNotContain(context.Model.GetEntityTypes(), entity => entity.ClrType.Name.StartsWith("IdentityRole", StringComparison.Ordinal));
    }

    [Fact]
    public void UserNamesAreUniqueAndAccountFlagsHaveSafeDefaults()
    {
        using var context = new DentalLabDbContextFactory().CreateDbContext([]);
        var user = context.Model.FindEntityType(typeof(ApplicationUser))!;

        var userNameIndex = user.GetIndexes().Single(index => index.Properties.Single().Name == nameof(ApplicationUser.NormalizedUserName));
        Assert.True(userNameIndex.IsUnique);

        Assert.Equal(true, user.FindProperty(nameof(ApplicationUser.IsActive))!.GetDefaultValue());
        Assert.Equal(true, user.FindProperty(nameof(ApplicationUser.CanLogin))!.GetDefaultValue());
        Assert.Equal(false, user.FindProperty(nameof(ApplicationUser.MustChangePassword))!.GetDefaultValue());
    }
}
