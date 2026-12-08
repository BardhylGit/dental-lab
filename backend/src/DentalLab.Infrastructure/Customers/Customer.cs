using DentalLab.Application.Customers;
using DentalLab.Domain.Common;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Customers;

/// <summary>
/// The billing party (D001, T10): a dental clinic or an independent dentist. Invoices, payments and
/// statements always belong to a customer. Customers are deactivated rather than deleted once other
/// records refer to them; an inactive customer keeps its history but can't be used on new documents.
/// </summary>
public sealed class Customer
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Optional business identifier (NIPT), upper case; unique when present.</summary>
    public string? BusinessIdentifier { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Address { get; set; }

    /// <summary>The currency proposed for the customer's new documents (<c>ALL</c> or <c>EUR</c>). Never converts anything.</summary>
    public string DefaultCurrency { get; set; } = Currencies.All;

    public bool IsActive { get; set; } = true;

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }

    public List<Dentist> Dentists { get; } = [];
}

/// <summary>
/// A dentist contact of one customer (D001). Not a billing party: no prices, balances or documents of
/// its own. Later, an order may reference one dentist of the order's own customer.
/// </summary>
public sealed class Dentist
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    public string FullName { get; set; } = string.Empty;

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("customers", DbSchemas.Customers, table =>
        {
            table.HasCheckConstraint("ck_customers_default_currency", "\"DefaultCurrency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_customers_name_not_blank", "btrim(\"Name\") <> ''");
        });
        builder.HasKey(customer => customer.Id);
        builder.Property(customer => customer.Id).ValueGeneratedNever();
        builder.Property(customer => customer.Name).HasMaxLength(CustomerLimits.MaxNameLength).IsRequired();
        builder.Property(customer => customer.BusinessIdentifier).HasMaxLength(CustomerLimits.MaxBusinessIdentifierLength);
        builder.Property(customer => customer.Phone).HasMaxLength(CustomerLimits.MaxPhoneLength);
        builder.Property(customer => customer.Email).HasMaxLength(CustomerLimits.MaxEmailLength);
        builder.Property(customer => customer.Address).HasMaxLength(CustomerLimits.MaxAddressLength);
        builder.Property(customer => customer.DefaultCurrency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(customer => customer.Version).IsRowVersion();

        builder.HasIndex(customer => customer.BusinessIdentifier).IsUnique().HasFilter("\"BusinessIdentifier\" IS NOT NULL");
        builder.HasIndex(customer => customer.Name);

        builder.HasMany(customer => customer.Dentists).WithOne().HasForeignKey(dentist => dentist.CustomerId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DentistConfiguration : IEntityTypeConfiguration<Dentist>
{
    public void Configure(EntityTypeBuilder<Dentist> builder)
    {
        builder.ToTable("dentists", DbSchemas.Customers, table =>
            table.HasCheckConstraint("ck_dentists_full_name_not_blank", "btrim(\"FullName\") <> ''"));
        builder.HasKey(dentist => dentist.Id);
        builder.Property(dentist => dentist.Id).ValueGeneratedNever();
        builder.Property(dentist => dentist.FullName).HasMaxLength(CustomerLimits.MaxDentistNameLength).IsRequired();
        builder.Property(dentist => dentist.Phone).HasMaxLength(CustomerLimits.MaxPhoneLength);
        builder.Property(dentist => dentist.Email).HasMaxLength(CustomerLimits.MaxEmailLength);
        builder.Property(dentist => dentist.Version).IsRowVersion();

        builder.HasIndex(dentist => new { dentist.CustomerId, dentist.FullName });
    }
}
