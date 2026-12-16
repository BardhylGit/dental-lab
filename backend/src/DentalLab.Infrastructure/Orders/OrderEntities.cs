using DentalLab.Application.Catalog;
using DentalLab.Application.Orders;
using DentalLab.Domain.Orders;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Orders;

/// <summary>
/// A laboratory order (T15, D001–D006): one billing customer, an optional dentist contact of that
/// customer, an optional free-text patient reference (no patient registry), one currency, lines with
/// price snapshots and assigned employees. Numbered <c>ORD-YYYY-NNNNN</c> at creation. Orders are never
/// deleted. Customer and currency are fixed at creation.
/// </summary>
public sealed class Order
{
    public Guid Id { get; set; }

    public string Number { get; set; } = string.Empty;

    public Guid CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public Guid? DentistId { get; set; }

    public Dentist? Dentist { get; set; }

    /// <summary>Optional free text (initials or the clinic's own code, D002). Never logged or audited.</summary>
    public string? PatientReference { get; set; }

    /// <summary>The business date the work was received (Europe/Tirane).</summary>
    public DateOnly ReceivedDate { get; set; }

    /// <summary>The optional planned delivery date.</summary>
    public DateOnly? DueDate { get; set; }

    public string? Notes { get; set; }

    public string Currency { get; set; } = string.Empty;

    /// <summary>An <see cref="OrderStatuses"/> value; <see cref="OrderStatuses.Initial"/> at creation (transitions: T16).</summary>
    public string Status { get; set; } = OrderStatuses.Initial;

    /// <summary>Σ line totals, computed by the server.</summary>
    public decimal Total { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid? CreatedByUserId { get; set; }

    /// <summary>The client's <c>Idempotency-Key</c> of the creating request (unique).</summary>
    public Guid IdempotencyKey { get; set; }

    /// <summary>SHA-256 (hex) of the creating request, to tell a retry from a different request with a reused key.</summary>
    public string RequestFingerprint { get; set; } = string.Empty;

    /// <summary>
    /// The issued direct quotation this order was converted from (T21), set once at creation and never
    /// changed; unique, so a quotation produces at most one order. Configured by the quotations module.
    /// </summary>
    public Guid? SourceQuotationId { get; set; }

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>); every change to lines or assignments also writes the order row.</summary>
    public uint Version { get; set; }

    public List<OrderItem> Items { get; } = [];

    public List<OrderAssignment> Assignments { get; } = [];
}

/// <summary>
/// An order line: a product with a whole quantity, informational teeth/arch/shade, the product snapshot
/// (code, name, unit) and the price snapshot (standard, suggested and final unit price with its source,
/// ADR 0004). Catalog and price changes never touch it.
/// </summary>
public sealed class OrderItem
{
    public Guid Id { get; set; }

    public Guid OrderId { get; set; }

    /// <summary>The order's currency, repeated so the database guarantees one currency per order.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>Display order within the order (1-based).</summary>
    public int LineNumber { get; set; }

    public Guid ProductId { get; set; }

    public string ProductCode { get; set; } = string.Empty;

    public string ProductName { get; set; } = string.Empty;

    public string ProductUnit { get; set; } = string.Empty;

    public int Quantity { get; set; }

    /// <summary>Permanent FDI teeth, ascending and distinct (informational).</summary>
    public int[] Teeth { get; set; } = [];

    public string? Arch { get; set; }

    public string? Shade { get; set; }

    public decimal? StandardPrice { get; set; }

    public decimal? SuggestedPrice { get; set; }

    public decimal UnitPrice { get; set; }

    public string PriceSource { get; set; } = string.Empty;

    public decimal LineTotal { get; set; }
}

/// <summary>An employee assigned to an order (D003): any user, including users without login.</summary>
public sealed class OrderAssignment
{
    public Guid OrderId { get; set; }

    public Guid UserId { get; set; }

    public ApplicationUser? User { get; set; }

    public DateTime AssignedAt { get; set; }
}

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("orders", DbSchemas.Orders, table =>
        {
            table.HasCheckConstraint("ck_orders_number_format", "\"Number\" ~ '^ORD-[0-9]{4}-[0-9]{5,}$'");
            table.HasCheckConstraint("ck_orders_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_orders_status", "\"Status\" IN ('Pending', 'InProgress', 'Ready', 'Delivered', 'Cancelled')");
            table.HasCheckConstraint("ck_orders_total_not_negative", "\"Total\" >= 0");
            table.HasCheckConstraint("ck_orders_total_all_whole", "\"Currency\" <> 'ALL' OR \"Total\" = trunc(\"Total\")");
            table.HasCheckConstraint("ck_orders_due_after_received", "\"DueDate\" IS NULL OR \"DueDate\" >= \"ReceivedDate\"");
            table.HasCheckConstraint("ck_orders_fingerprint", "\"RequestFingerprint\" ~ '^[0-9a-f]{64}$'");
        });
        builder.HasKey(order => order.Id);
        builder.Property(order => order.Id).ValueGeneratedNever();
        builder.Property(order => order.Number).HasMaxLength(20).IsRequired();
        builder.Property(order => order.PatientReference).HasMaxLength(OrderLimits.MaxPatientReferenceLength);
        builder.Property(order => order.Notes).HasMaxLength(OrderLimits.MaxNotesLength);
        builder.Property(order => order.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(order => order.Status).HasMaxLength(20).IsRequired();
        builder.Property(order => order.Total).HasPrecision(18, 2);
        builder.Property(order => order.RequestFingerprint).HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(order => order.Version).IsRowVersion();

        builder.HasIndex(order => order.Number).IsUnique();
        builder.HasIndex(order => order.IdempotencyKey).IsUnique();
        builder.HasIndex(order => order.SourceQuotationId).IsUnique();
        builder.HasIndex(order => new { order.CustomerId, order.CreatedAt });
        builder.HasIndex(order => order.Status);
        builder.HasIndex(order => order.CreatedAt);

        // Lines reference (Id, Currency): one currency per order, enforced by the database.
        builder.HasAlternateKey(order => new { order.Id, order.Currency });

        // History is kept: customers, dentists and users referenced by an order can't be deleted.
        builder.HasOne(order => order.Customer).WithMany().HasForeignKey(order => order.CustomerId).OnDelete(DeleteBehavior.Restrict);

        // The dentist belongs to the order's customer: the foreign key is (DentistId, CustomerId).
        builder.HasOne(order => order.Dentist).WithMany()
            .HasForeignKey(order => new { order.DentistId, order.CustomerId })
            .HasPrincipalKey(dentist => new { dentist.Id, dentist.CustomerId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(order => order.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);

        // Lines and assignments are parts of the order (orders themselves are never deleted).
        builder.HasMany(order => order.Items).WithOne()
            .HasForeignKey(item => new { item.OrderId, item.Currency })
            .HasPrincipalKey(order => new { order.Id, order.Currency })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(order => order.Assignments).WithOne().HasForeignKey(assignment => assignment.OrderId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> builder)
    {
        var permanentTeeth = string.Join(", ", FdiTeeth.Permanent);
        builder.ToTable("order_items", DbSchemas.Orders, table =>
        {
            table.HasCheckConstraint("ck_order_items_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_order_items_line_number_positive", "\"LineNumber\" > 0");
            table.HasCheckConstraint("ck_order_items_quantity_positive", "\"Quantity\" > 0");
            table.HasCheckConstraint("ck_order_items_teeth", $"\"Teeth\" <@ ARRAY[{permanentTeeth}]::integer[] AND cardinality(\"Teeth\") <= 32");
            table.HasCheckConstraint("ck_order_items_arch", "\"Arch\" IS NULL OR \"Arch\" IN ('Upper', 'Lower', 'Both')");
            table.HasCheckConstraint("ck_order_items_price_source", "\"PriceSource\" IN ('Standard', 'Customer', 'Manual')");
            table.HasCheckConstraint(
                "ck_order_items_prices_not_negative",
                "\"UnitPrice\" >= 0 AND \"LineTotal\" >= 0 AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" >= 0) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" >= 0)");
            table.HasCheckConstraint(
                "ck_order_items_all_whole",
                "\"Currency\" <> 'ALL' OR (\"UnitPrice\" = trunc(\"UnitPrice\") AND \"LineTotal\" = trunc(\"LineTotal\")"
                + " AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" = trunc(\"StandardPrice\")) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" = trunc(\"SuggestedPrice\")))");
            table.HasCheckConstraint(
                "ck_order_items_line_total",
                "\"LineTotal\" = round(\"Quantity\" * \"UnitPrice\", CASE WHEN \"Currency\" = 'ALL' THEN 0 ELSE 2 END)");
        });
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(item => item.ProductCode).HasMaxLength(CatalogLimits.MaxCodeLength).IsRequired();
        builder.Property(item => item.ProductName).HasMaxLength(CatalogLimits.MaxNameLength).IsRequired();
        builder.Property(item => item.ProductUnit).HasMaxLength(CatalogLimits.MaxUnitLength).IsRequired();
        builder.Property(item => item.Teeth).IsRequired();
        builder.Property(item => item.Arch).HasMaxLength(10);
        builder.Property(item => item.Shade).HasMaxLength(OrderLimits.MaxShadeLength);
        builder.Property(item => item.StandardPrice).HasPrecision(18, 2);
        builder.Property(item => item.SuggestedPrice).HasPrecision(18, 2);
        builder.Property(item => item.UnitPrice).HasPrecision(18, 2);
        builder.Property(item => item.PriceSource).HasMaxLength(10).IsRequired();
        builder.Property(item => item.LineTotal).HasPrecision(18, 2);

        builder.HasIndex(item => new { item.OrderId, item.LineNumber });
        builder.HasIndex(item => item.ProductId);
        builder.HasOne<Product>().WithMany().HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OrderAssignmentConfiguration : IEntityTypeConfiguration<OrderAssignment>
{
    public void Configure(EntityTypeBuilder<OrderAssignment> builder)
    {
        builder.ToTable("order_assignments", DbSchemas.Orders);
        builder.HasKey(assignment => new { assignment.OrderId, assignment.UserId });
        builder.HasIndex(assignment => assignment.UserId);
        builder.HasOne(assignment => assignment.User).WithMany().HasForeignKey(assignment => assignment.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
