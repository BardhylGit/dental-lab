using DentalLab.Application.Catalog;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Catalog;

/// <summary>A category of products and services (T12), only for grouping the catalog. Names are unique ignoring case.</summary>
public sealed class ProductCategory
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Upper-case name for case-insensitive uniqueness.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

/// <summary>
/// A product or service the laboratory offers (T12). The code is unique (upper case). Products are
/// deactivated rather than deleted once documents refer to them; documents keep their own snapshot
/// of code, name and prices (ADR 0004), so catalog changes never alter history.
/// </summary>
public sealed class Product
{
    public Guid Id { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Unit of sale as shown on documents (for example "copë"). Document quantities are whole numbers.</summary>
    public string Unit { get; set; } = string.Empty;

    public Guid? CategoryId { get; set; }

    public ProductCategory? Category { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Optimistic-concurrency token (PostgreSQL <c>xmin</c>) of the product and its standard prices:
    /// a price change also writes the product row.
    /// </summary>
    public uint Version { get; set; }

    public List<ProductPrice> Prices { get; } = [];
}

/// <summary>
/// A standard price of a product in one currency (D007): at most one per product and currency,
/// never negative, an ALL amount is a whole number. No row means "no price in this currency".
/// </summary>
public sealed class ProductPrice
{
    public Guid ProductId { get; set; }

    public string Currency { get; set; } = string.Empty;

    public decimal Amount { get; set; }
}

/// <summary>
/// A customer's own price for a product in one currency (T13): at most one per customer, product and
/// currency; never negative; an ALL amount is a whole number. It is current pricing configuration, not
/// history: documents keep their own price snapshot. No row means the standard price applies.
/// </summary>
public sealed class CustomerProductPrice
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    public Guid ProductId { get; set; }

    public Product? Product { get; set; }

    public string Currency { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

internal sealed class ProductCategoryConfiguration : IEntityTypeConfiguration<ProductCategory>
{
    public void Configure(EntityTypeBuilder<ProductCategory> builder)
    {
        builder.ToTable("product_categories", DbSchemas.Catalog, table =>
            table.HasCheckConstraint("ck_product_categories_name_not_blank", "btrim(\"Name\") <> ''"));
        builder.HasKey(category => category.Id);
        builder.Property(category => category.Id).ValueGeneratedNever();
        builder.Property(category => category.Name).HasMaxLength(CatalogLimits.MaxCategoryNameLength).IsRequired();
        builder.Property(category => category.NormalizedName).HasMaxLength(CatalogLimits.MaxCategoryNameLength).IsRequired();
        builder.Property(category => category.Version).IsRowVersion();
        builder.HasIndex(category => category.NormalizedName).IsUnique();
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("products", DbSchemas.Catalog, table =>
        {
            table.HasCheckConstraint("ck_products_code_upper", "\"Code\" = upper(btrim(\"Code\")) AND \"Code\" <> ''");
            table.HasCheckConstraint("ck_products_name_not_blank", "btrim(\"Name\") <> ''");
            table.HasCheckConstraint("ck_products_unit_not_blank", "btrim(\"Unit\") <> ''");
        });
        builder.HasKey(product => product.Id);
        builder.Property(product => product.Id).ValueGeneratedNever();
        builder.Property(product => product.Code).HasMaxLength(CatalogLimits.MaxCodeLength).IsRequired();
        builder.Property(product => product.Name).HasMaxLength(CatalogLimits.MaxNameLength).IsRequired();
        builder.Property(product => product.Unit).HasMaxLength(CatalogLimits.MaxUnitLength).IsRequired();
        builder.Property(product => product.Version).IsRowVersion();

        builder.HasIndex(product => product.Code).IsUnique();
        builder.HasIndex(product => product.Name);
        builder.HasOne(product => product.Category).WithMany().HasForeignKey(product => product.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(product => product.Prices).WithOne().HasForeignKey(price => price.ProductId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ProductPriceConfiguration : IEntityTypeConfiguration<ProductPrice>
{
    public void Configure(EntityTypeBuilder<ProductPrice> builder)
    {
        builder.ToTable("product_prices", DbSchemas.Catalog, table =>
        {
            table.HasCheckConstraint("ck_product_prices_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_product_prices_amount_not_negative", "\"Amount\" >= 0");
            table.HasCheckConstraint("ck_product_prices_all_whole", "\"Currency\" <> 'ALL' OR \"Amount\" = trunc(\"Amount\")");
        });
        builder.HasKey(price => new { price.ProductId, price.Currency });
        builder.Property(price => price.Currency).HasMaxLength(3).IsFixedLength();
        builder.Property(price => price.Amount).HasPrecision(18, 2);
    }
}

internal sealed class CustomerProductPriceConfiguration : IEntityTypeConfiguration<CustomerProductPrice>
{
    public void Configure(EntityTypeBuilder<CustomerProductPrice> builder)
    {
        builder.ToTable("customer_prices", DbSchemas.Catalog, table =>
        {
            table.HasCheckConstraint("ck_customer_prices_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_customer_prices_amount_not_negative", "\"Amount\" >= 0");
            table.HasCheckConstraint("ck_customer_prices_all_whole", "\"Currency\" <> 'ALL' OR \"Amount\" = trunc(\"Amount\")");
        });
        builder.HasKey(price => price.Id);
        builder.Property(price => price.Id).ValueGeneratedNever();
        builder.Property(price => price.Currency).HasMaxLength(3).IsFixedLength();
        builder.Property(price => price.Amount).HasPrecision(18, 2);
        builder.Property(price => price.Version).IsRowVersion();

        builder.HasIndex(price => new { price.CustomerId, price.ProductId, price.Currency }).IsUnique();
        builder.HasIndex(price => price.ProductId);

        // Pricing configuration goes with its customer or product (both deletable only without history).
        builder.HasOne<Customers.Customer>().WithMany().HasForeignKey(price => price.CustomerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(price => price.Product).WithMany().HasForeignKey(price => price.ProductId).OnDelete(DeleteBehavior.Cascade);
    }
}
