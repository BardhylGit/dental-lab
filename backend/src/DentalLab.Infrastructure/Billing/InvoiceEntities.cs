using DentalLab.Application.Billing;
using DentalLab.Application.Catalog;
using DentalLab.Domain.Billing;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Orders;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Billing;

/// <summary>
/// An invoice (T23, D012): one billing customer, one currency, and either direct lines priced by the
/// resolver (<see cref="InvoiceKinds.Direct"/>, optionally with a dentist contact and a patient reference)
/// or the copied lines of whole orders (<see cref="InvoiceKinds.Orders"/>, through <see cref="Orders"/>).
/// A draft has no number and reserves nothing; issuing numbers it <c>INV-YYYY-NNNNN</c>, dates it, stores
/// its PDF snapshot (<see cref="PdfId"/>), activates its order links and makes it immutable. Invoices are
/// never deleted. There is no payment status: it is derived from payment allocations (T26).
/// </summary>
public sealed class Invoice
{
    public Guid Id { get; set; }

    /// <summary>Null until issued.</summary>
    public string? Number { get; set; }

    /// <summary>An <see cref="InvoiceKinds"/> value, fixed at creation.</summary>
    public string Kind { get; set; } = InvoiceKinds.Direct;

    public Guid CustomerId { get; set; }

    public Customer? Customer { get; set; }

    /// <summary>Direct invoices only (an order invoice keeps the dentist on its orders).</summary>
    public Guid? DentistId { get; set; }

    public Dentist? Dentist { get; set; }

    /// <summary>Direct invoices only; optional free text (D002). Never logged or audited.</summary>
    public string? PatientReference { get; set; }

    public string Currency { get; set; } = string.Empty;

    /// <summary>An <see cref="InvoiceStatuses"/> value. Order links follow it through the database (see <see cref="InvoiceOrder.InvoiceStatus"/>).</summary>
    public string Status { get; set; } = InvoiceStatuses.Draft;

    /// <summary>The Europe/Tirane business date of issuance, set by the server; not editable. No due date (D012).</summary>
    public DateOnly? IssueDate { get; set; }

    public string? Notes { get; set; }

    /// <summary>Σ line totals, computed by the server.</summary>
    public decimal Total { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public Guid? CreatedByUserId { get; set; }

    public DateTime? IssuedAt { get; set; }

    public Guid? IssuedByUserId { get; set; }

    /// <summary>The client's <c>Idempotency-Key</c> of the issuing request (unique).</summary>
    public Guid? IssueIdempotencyKey { get; set; }

    /// <summary>SHA-256 (hex) of the issuing request (invoice and version), to tell a retry from another request.</summary>
    public string? IssueRequestFingerprint { get; set; }

    /// <summary>The PDF row (<c>documents.document_pdfs</c>) written by the issuing transaction.</summary>
    public Guid? PdfId { get; set; }

    /// <summary>Optimistic-concurrency token (<c>xmin</c>); every change to lines or orders also writes this row.</summary>
    public uint Version { get; set; }

    public List<InvoiceItem> Items { get; } = [];

    public List<InvoiceOrder> Orders { get; } = [];
}

/// <summary>
/// An invoice line: product snapshot (code, name, unit), whole quantity and price snapshot (standard,
/// suggested and final unit price with its source). Order lines are copies of the order line's snapshot
/// and keep the ids of their order and order line; direct lines are priced by the resolver.
/// </summary>
public sealed class InvoiceItem
{
    public Guid Id { get; set; }

    public Guid InvoiceId { get; set; }

    /// <summary>The invoice's currency, repeated so the database guarantees one currency per invoice.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>The invoice's kind, repeated so the database guarantees that only order invoices have order lines.</summary>
    public string InvoiceKind { get; set; } = InvoiceKinds.Direct;

    public int LineNumber { get; set; }

    /// <summary>The order the line was copied from (order invoices only); one of the invoice's <see cref="Invoice.Orders"/>.</summary>
    public Guid? SourceOrderId { get; set; }

    /// <summary>
    /// The order line it was copied from (traceability). No foreign key: a draft never blocks editing the
    /// order, and issuance compares the copy with the order's current lines (D012).
    /// </summary>
    public Guid? SourceOrderItemId { get; set; }

    public Guid ProductId { get; set; }

    public string ProductCode { get; set; } = string.Empty;

    public string ProductName { get; set; } = string.Empty;

    public string ProductUnit { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public decimal? StandardPrice { get; set; }

    public decimal? SuggestedPrice { get; set; }

    public decimal UnitPrice { get; set; }

    public string PriceSource { get; set; } = string.Empty;

    public decimal LineTotal { get; set; }
}

/// <summary>
/// An order on an invoice (D012). <see cref="InvoiceStatus"/> is the invoice's status, kept equal by the
/// database (foreign key on <c>(InvoiceId, InvoiceStatus)</c> with <c>ON UPDATE CASCADE</c>); the partial
/// unique index on <see cref="OrderId"/> where it is <c>Issued</c> allows an order on any number of drafts
/// and cancelled invoices but on at most one active issued invoice. Cancelling the invoice (T24) releases
/// the order in the same statement and keeps the row as history.
/// </summary>
public sealed class InvoiceOrder
{
    public Guid InvoiceId { get; set; }

    public Guid OrderId { get; set; }

    public Order? Order { get; set; }

    /// <summary>The invoice's (and the order's) customer: the database refuses an order of another customer.</summary>
    public Guid CustomerId { get; set; }

    /// <summary>The invoice's (and the order's) currency: the database refuses an order in another currency.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>Always <see cref="InvoiceKinds.Orders"/>: a direct invoice can't have order links.</summary>
    public string InvoiceKind { get; set; } = InvoiceKinds.Orders;

    /// <summary>Written as <c>Draft</c>; afterwards maintained by the database from the invoice row.</summary>
    public string InvoiceStatus { get; set; } = InvoiceStatuses.Draft;
}

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.ToTable("invoices", DbSchemas.Billing, table =>
        {
            table.HasCheckConstraint("ck_invoices_number_format", "\"Number\" IS NULL OR \"Number\" ~ '^INV-[0-9]{4}-[0-9]{5,}$'");
            table.HasCheckConstraint("ck_invoices_kind", "\"Kind\" IN ('Direct', 'Orders')");
            table.HasCheckConstraint("ck_invoices_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_invoices_status", "\"Status\" IN ('Draft', 'Issued', 'Cancelled')");
            table.HasCheckConstraint("ck_invoices_total_not_negative", "\"Total\" >= 0");
            table.HasCheckConstraint("ck_invoices_total_all_whole", "\"Currency\" <> 'ALL' OR \"Total\" = trunc(\"Total\")");

            // Only a direct invoice names a dentist or a patient (an order invoice keeps them on its orders).
            table.HasCheckConstraint("ck_invoices_order_parties", "\"Kind\" = 'Direct' OR (\"DentistId\" IS NULL AND \"PatientReference\" IS NULL)");

            // A draft has no number; an issued invoice has one.
            table.HasCheckConstraint("ck_invoices_number_status", "(\"Status\" <> 'Draft' OR \"Number\" IS NULL) AND (\"Status\" <> 'Issued' OR \"Number\" IS NOT NULL)");

            // Issuance sets number, date, time, idempotency data and PDF together.
            table.HasCheckConstraint(
                "ck_invoices_issue_fields",
                "(\"Number\" IS NULL) = (\"IssueDate\" IS NULL) AND (\"Number\" IS NULL) = (\"IssuedAt\" IS NULL) AND (\"Number\" IS NULL) = (\"PdfId\" IS NULL)"
                + " AND (\"Number\" IS NULL) = (\"IssueIdempotencyKey\" IS NULL) AND (\"Number\" IS NULL) = (\"IssueRequestFingerprint\" IS NULL)");
            table.HasCheckConstraint("ck_invoices_fingerprint", "\"IssueRequestFingerprint\" IS NULL OR \"IssueRequestFingerprint\" ~ '^[0-9a-f]{64}$'");
        });
        builder.HasKey(invoice => invoice.Id);
        builder.Property(invoice => invoice.Id).ValueGeneratedNever();
        builder.Property(invoice => invoice.Number).HasMaxLength(20);
        builder.Property(invoice => invoice.Kind).HasMaxLength(10).IsRequired();
        builder.Property(invoice => invoice.PatientReference).HasMaxLength(InvoiceLimits.MaxPatientReferenceLength);
        builder.Property(invoice => invoice.Notes).HasMaxLength(InvoiceLimits.MaxNotesLength);
        builder.Property(invoice => invoice.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(invoice => invoice.Status).HasMaxLength(20).IsRequired();
        builder.Property(invoice => invoice.Total).HasPrecision(18, 2);
        builder.Property(invoice => invoice.IssueRequestFingerprint).HasMaxLength(64).IsFixedLength();
        builder.Property(invoice => invoice.Version).IsRowVersion();

        builder.HasIndex(invoice => invoice.Number).IsUnique();
        builder.HasIndex(invoice => invoice.IssueIdempotencyKey).IsUnique();
        builder.HasIndex(invoice => invoice.PdfId).IsUnique();
        builder.HasIndex(invoice => new { invoice.CustomerId, invoice.CreatedAt });
        builder.HasIndex(invoice => invoice.Status);
        builder.HasIndex(invoice => invoice.CreatedAt);
        builder.HasIndex(invoice => invoice.IssueDate);

        // Lines reference (Id, Currency, Kind) and order links (Id, CustomerId, Currency, Kind): one currency
        // and one customer per invoice, order lines and links only on order invoices, enforced by the database.
        // The unique (Id, Status) the links follow is created by the migration (EF can't modify key values).
        builder.HasAlternateKey(invoice => new { invoice.Id, invoice.Currency, invoice.Kind });
        builder.HasAlternateKey(invoice => new { invoice.Id, invoice.CustomerId, invoice.Currency, invoice.Kind });

        // History is kept: referenced customers, dentists and users can't be deleted.
        builder.HasOne(invoice => invoice.Customer).WithMany().HasForeignKey(invoice => invoice.CustomerId).OnDelete(DeleteBehavior.Restrict);

        // The dentist belongs to the invoice's customer: the foreign key is (DentistId, CustomerId).
        builder.HasOne(invoice => invoice.Dentist).WithMany()
            .HasForeignKey(invoice => new { invoice.DentistId, invoice.CustomerId })
            .HasPrincipalKey(dentist => new { dentist.Id, dentist.CustomerId })
            .OnDelete(DeleteBehavior.Restrict);

        // The PDF row belongs to this invoice and carries its number (the quotation pattern, T20).
        builder.HasOne<DocumentPdf>().WithMany()
            .HasForeignKey(invoice => new { invoice.PdfId, invoice.Id, invoice.Number })
            .HasPrincipalKey(pdf => new { pdf.Id, pdf.DocumentId, pdf.DocumentNumber })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(invoice => invoice.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(invoice => invoice.IssuedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(invoice => invoice.Items).WithOne()
            .HasForeignKey(item => new { item.InvoiceId, item.Currency, item.InvoiceKind })
            .HasPrincipalKey(invoice => new { invoice.Id, invoice.Currency, invoice.Kind })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(invoice => invoice.Orders).WithOne()
            .HasForeignKey(link => new { link.InvoiceId, link.CustomerId, link.Currency, link.InvoiceKind })
            .HasPrincipalKey(invoice => new { invoice.Id, invoice.CustomerId, invoice.Currency, invoice.Kind })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InvoiceItemConfiguration : IEntityTypeConfiguration<InvoiceItem>
{
    public void Configure(EntityTypeBuilder<InvoiceItem> builder)
    {
        builder.ToTable("invoice_items", DbSchemas.Billing, table =>
        {
            table.HasCheckConstraint("ck_invoice_items_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_invoice_items_line_number_positive", "\"LineNumber\" > 0");
            table.HasCheckConstraint("ck_invoice_items_quantity_positive", "\"Quantity\" > 0");
            table.HasCheckConstraint("ck_invoice_items_price_source", "\"PriceSource\" IN ('Standard', 'Customer', 'Manual')");

            // Direct lines have no order; order lines name their order and order line.
            table.HasCheckConstraint(
                "ck_invoice_items_source",
                "(\"InvoiceKind\" = 'Direct' AND \"SourceOrderId\" IS NULL AND \"SourceOrderItemId\" IS NULL)"
                + " OR (\"InvoiceKind\" = 'Orders' AND \"SourceOrderId\" IS NOT NULL AND \"SourceOrderItemId\" IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_invoice_items_prices_not_negative",
                "\"UnitPrice\" >= 0 AND \"LineTotal\" >= 0 AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" >= 0) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" >= 0)");
            table.HasCheckConstraint(
                "ck_invoice_items_all_whole",
                "\"Currency\" <> 'ALL' OR (\"UnitPrice\" = trunc(\"UnitPrice\") AND \"LineTotal\" = trunc(\"LineTotal\")"
                + " AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" = trunc(\"StandardPrice\")) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" = trunc(\"SuggestedPrice\")))");
            table.HasCheckConstraint(
                "ck_invoice_items_line_total",
                "\"LineTotal\" = round(\"Quantity\" * \"UnitPrice\", CASE WHEN \"Currency\" = 'ALL' THEN 0 ELSE 2 END)");
        });
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(item => item.InvoiceKind).HasMaxLength(10).IsRequired();
        builder.Property(item => item.ProductCode).HasMaxLength(CatalogLimits.MaxCodeLength).IsRequired();
        builder.Property(item => item.ProductName).HasMaxLength(CatalogLimits.MaxNameLength).IsRequired();
        builder.Property(item => item.ProductUnit).HasMaxLength(CatalogLimits.MaxUnitLength).IsRequired();
        builder.Property(item => item.StandardPrice).HasPrecision(18, 2);
        builder.Property(item => item.SuggestedPrice).HasPrecision(18, 2);
        builder.Property(item => item.UnitPrice).HasPrecision(18, 2);
        builder.Property(item => item.PriceSource).HasMaxLength(10).IsRequired();
        builder.Property(item => item.LineTotal).HasPrecision(18, 2);

        builder.HasIndex(item => new { item.InvoiceId, item.LineNumber });
        builder.HasIndex(item => item.ProductId);
        builder.HasOne<Product>().WithMany().HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);

        // An order line belongs to one of the invoice's orders.
        builder.HasOne<InvoiceOrder>().WithMany()
            .HasForeignKey(item => new { item.InvoiceId, item.SourceOrderId })
            .HasPrincipalKey(link => new { link.InvoiceId, link.OrderId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InvoiceOrderConfiguration : IEntityTypeConfiguration<InvoiceOrder>
{
    /// <summary>The partial unique index that allows an order on at most one active issued invoice.</summary>
    public const string ActiveOrderIndexName = "IX_invoice_orders_OrderId_active";

    public void Configure(EntityTypeBuilder<InvoiceOrder> builder)
    {
        builder.ToTable("invoice_orders", DbSchemas.Billing, table =>
        {
            table.HasCheckConstraint("ck_invoice_orders_kind", "\"InvoiceKind\" = 'Orders'");
            table.HasCheckConstraint("ck_invoice_orders_invoice_status", "\"InvoiceStatus\" IN ('Draft', 'Issued', 'Cancelled')");
        });
        builder.HasKey(link => new { link.InvoiceId, link.OrderId });
        builder.Property(link => link.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(link => link.InvoiceKind).HasMaxLength(10).IsRequired();
        builder.Property(link => link.InvoiceStatus).HasMaxLength(20).IsRequired();

        builder.HasIndex(link => link.OrderId, "IX_invoice_orders_OrderId");
        builder.HasIndex(link => link.OrderId, ActiveOrderIndexName).IsUnique().HasFilter("\"InvoiceStatus\" = 'Issued'");

        // The order has the invoice's customer and currency: the foreign key is (OrderId, CustomerId, Currency).
        // Orders are never deleted; the link keeps the history even after the invoice is cancelled.
        builder.HasOne(link => link.Order).WithMany()
            .HasForeignKey(link => new { link.OrderId, link.CustomerId, link.Currency })
            .HasPrincipalKey(order => new { order.Id, order.CustomerId, order.Currency })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
