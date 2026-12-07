using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Identity;

/// <summary>Places the ASP.NET Core Identity user tables in the identity schema (ADR 0002).</summary>
internal sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> builder)
    {
        builder.ToTable("users", DbSchemas.Identity);
        builder.Property(user => user.FullName).HasMaxLength(AdministrationLimits.MaxFullNameLength).IsRequired();
        builder.Property(user => user.IsActive).HasDefaultValue(true);
        builder.Property(user => user.CanLogin).HasDefaultValue(true);
        builder.Property(user => user.MustChangePassword).HasDefaultValue(false);
        builder.Property(user => user.Version).IsRowVersion();

        // Exactly one role per user; a role with users can't be deleted.
        builder.HasOne(user => user.Role).WithMany().HasForeignKey(user => user.RoleId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>Application roles (D026) in the identity schema.</summary>
internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        builder.ToTable("roles", DbSchemas.Identity);
        builder.Property(role => role.Name).HasMaxLength(AdministrationLimits.MaxRoleNameLength).IsRequired();
        builder.Property(role => role.NormalizedName).HasMaxLength(AdministrationLimits.MaxRoleNameLength).IsRequired();
        builder.HasIndex(role => role.NormalizedName).IsUnique();
        builder.Property(role => role.Description).HasMaxLength(AdministrationLimits.MaxRoleDescriptionLength);
        builder.Property(role => role.Version).IsRowVersion();

        builder.HasMany(role => role.Permissions).WithOne().HasForeignKey(permission => permission.RoleId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Role → permission assignments; each pair at most once, and only catalog permissions.</summary>
internal sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> builder)
    {
        builder.ToTable("role_permissions", DbSchemas.Identity);
        builder.HasKey(permission => new { permission.RoleId, permission.Permission });
        builder.Property(permission => permission.Permission).HasMaxLength(Permissions.MaxLength);
        builder.HasOne<CatalogPermission>().WithMany().HasForeignKey(permission => permission.Permission).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>The permission catalog, seeded from <see cref="Permissions.All"/>.</summary>
internal sealed class CatalogPermissionConfiguration : IEntityTypeConfiguration<CatalogPermission>
{
    public void Configure(EntityTypeBuilder<CatalogPermission> builder)
    {
        builder.ToTable("permissions", DbSchemas.Identity);
        builder.HasKey(permission => permission.Code);
        builder.Property(permission => permission.Code).HasMaxLength(Permissions.MaxLength);
        builder.HasData(Permissions.All.Select(code => new CatalogPermission { Code = code }));
    }
}

internal sealed class UserClaimConfiguration : IEntityTypeConfiguration<IdentityUserClaim<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserClaim<Guid>> builder) => builder.ToTable("user_claims", DbSchemas.Identity);
}

internal sealed class UserLoginConfiguration : IEntityTypeConfiguration<IdentityUserLogin<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserLogin<Guid>> builder) => builder.ToTable("user_logins", DbSchemas.Identity);
}

internal sealed class UserTokenConfiguration : IEntityTypeConfiguration<IdentityUserToken<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserToken<Guid>> builder) => builder.ToTable("user_tokens", DbSchemas.Identity);
}
