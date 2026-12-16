using DentalLab.Application.Catalog;
using DentalLab.Application.Quotations;
using DentalLab.Domain.Orders;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Orders;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Quotations;

/// <summary>
/// A quotation (T20, D011): one billing customer, an optional dentist contact of that customer, an
/// optional patient reference, an optional source order, one currency, lines with product and price
/// snapshots. A draft has no number; issuing numbers it <c>QUO-YYYY-NNNNN</c>, dates it, stores its PDF
/// snapshot (<see cref="PdfId"/>) and makes it immutable. Quotations are never deleted.
/// </summary>
public sealed class Quotation
{
    public Guid Id { get; set; }

    /// <summary>Null until issued.</summary>
    public string? Number { get; set; }

    public Guid CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public Guid? DentistId { get; set; }

    public Dentist? Dentist { get; set; }

    /// <summary>Optional free text (D002). Never logged or audited.</summary>
    public string? PatientReference { get; set; }

    /// <summary>The order the lines were copied from; never changed by the quotation (D011).</summary>
    public Guid? SourceOrderId { get; set; }

    public Order? SourceOrder { get; set; }

    public string Currency { get; set; } = string.Empty;

    public string Status { get; set; } = Domain.Quotations.QuotationStatuses.Draft;

    /// <summary>The Europe/Tirane business date of issuance, set by the server.</summary>
    public DateOnly? IssueDate { get; set; }

    /// <summary>Informational validity (D011): never blocks issuance and never expires the quotation.</summary>
    public DateOnly? ValidUntil { get; set; }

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

    /// <summary>SHA-256 (hex) of the issuing request (quotation and version), to tell a retry from another request.</summary>
    public string? IssueRequestFingerprint { get; set; }

    /// <summary>The PDF row (<c>documents.document_pdfs</c>) written by the issuing transaction.</summary>
    public Guid? PdfId { get; set; }

    /// <summary>Optimistic-concurrency token (<c>xmin</c>); every change to the lines also writes this row.</summary>
    public uint Version { get; set; }

    public List<QuotationItem> Items { get; } = [];
}

/// <summary>
/// A quotation line: product snapshot (code, name, unit), whole quantity, informational teeth/arch/shade
/// and price snapshot (standard, suggested and final unit price with its source). Catalog changes never touch it.
/// </summary>
public sealed class QuotationItem
{
    public Guid Id { get; set; }

    public Guid QuotationId { get; set; }

    /// <summary>The quotation's currency, repeated so the database guarantees one currency per quotation.</summary>
    public string Currency { get; set; } = string.Empty;

    public int LineNumber { get; set; }

    public Guid ProductId { get; set; }

    public string ProductCode { get; set; } = string.Empty;

    public string ProductName { get; set; } = string.Empty;

    public string ProductUnit { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public int[] Teeth { get; set; } = [];

    public string? Arch { get; set; }

    public string? Shade { get; set; }

    public decimal? StandardPrice { get; set; }

    public decimal? SuggestedPrice { get; set; }

    public decimal UnitPrice { get; set; }

    public string PriceSource { get; set; } = string.Empty;

    public decimal LineTotal { get; set; }
}

internal sealed class QuotationConfiguration : IEntityTypeConfiguration<Quotation>
{
    public void Configure(EntityTypeBuilder<Quotation> builder)
    {
        builder.ToTable("quotations", DbSchemas.Quotations, table =>
        {
            table.HasCheckConstraint("ck_quotations_number_format", "\"Number\" IS NULL OR \"Number\" ~ '^QUO-[0-9]{4}-[0-9]{5,}$'");
            table.HasCheckConstraint("ck_quotations_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_quotations_status", "\"Status\" IN ('Draft', 'Issued', 'Cancelled')");
            table.HasCheckConstraint("ck_quotations_total_not_negative", "\"Total\" >= 0");
            table.HasCheckConstraint("ck_quotations_total_all_whole", "\"Currency\" <> 'ALL' OR \"Total\" = trunc(\"Total\")");

            // A draft has no number; an issued quotation has one (a cancelled draft never got one).
            table.HasCheckConstraint("ck_quotations_number_status", "(\"Status\" <> 'Draft' OR \"Number\" IS NULL) AND (\"Status\" <> 'Issued' OR \"Number\" IS NOT NULL)");

            // Issuance sets number, date, time, idempotency data and PDF together.
            table.HasCheckConstraint(
                "ck_quotations_issue_fields",
                "(\"Number\" IS NULL) = (\"IssueDate\" IS NULL) AND (\"Number\" IS NULL) = (\"IssuedAt\" IS NULL) AND (\"Number\" IS NULL) = (\"PdfId\" IS NULL)"
                + " AND (\"Number\" IS NULL) = (\"IssueIdempotencyKey\" IS NULL) AND (\"Number\" IS NULL) = (\"IssueRequestFingerprint\" IS NULL)");
            table.HasCheckConstraint("ck_quotations_fingerprint", "\"IssueRequestFingerprint\" IS NULL OR \"IssueRequestFingerprint\" ~ '^[0-9a-f]{64}$'");
        });
        builder.HasKey(quotation => quotation.Id);
        builder.Property(quotation => quotation.Id).ValueGeneratedNever();
        builder.Property(quotation => quotation.Number).HasMaxLength(20);
        builder.Property(quotation => quotation.PatientReference).HasMaxLength(QuotationLimits.MaxPatientReferenceLength);
        builder.Property(quotation => quotation.Notes).HasMaxLength(QuotationLimits.MaxNotesLength);
        builder.Property(quotation => quotation.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(quotation => quotation.Status).HasMaxLength(20).IsRequired();
        builder.Property(quotation => quotation.Total).HasPrecision(18, 2);
        builder.Property(quotation => quotation.IssueRequestFingerprint).HasMaxLength(64).IsFixedLength();
        builder.Property(quotation => quotation.Version).IsRowVersion();

        builder.HasIndex(quotation => quotation.Number).IsUnique();
        builder.HasIndex(quotation => quotation.IssueIdempotencyKey).IsUnique();
        builder.HasIndex(quotation => quotation.PdfId).IsUnique();
        builder.HasIndex(quotation => new { quotation.CustomerId, quotation.CreatedAt });
        builder.HasIndex(quotation => quotation.Status);
        builder.HasIndex(quotation => quotation.CreatedAt);
        builder.HasIndex(quotation => quotation.IssueDate);

        // Lines reference (Id, Currency): one currency per quotation, enforced by the database.
        builder.HasAlternateKey(quotation => new { quotation.Id, quotation.Currency });

        // History is kept: referenced customers, dentists, orders and users can't be deleted.
        builder.HasOne(quotation => quotation.Customer).WithMany().HasForeignKey(quotation => quotation.CustomerId).OnDelete(DeleteBehavior.Restrict);

        // The dentist belongs to the quotation's customer: the foreign key is (DentistId, CustomerId).
        builder.HasOne(quotation => quotation.Dentist).WithMany()
            .HasForeignKey(quotation => new { quotation.DentistId, quotation.CustomerId })
            .HasPrincipalKey(dentist => new { dentist.Id, dentist.CustomerId })
            .OnDelete(DeleteBehavior.Restrict);

        // The source order has the quotation's currency: the foreign key is (SourceOrderId, Currency).
        builder.HasOne(quotation => quotation.SourceOrder).WithMany()
            .HasForeignKey(quotation => new { quotation.SourceOrderId, quotation.Currency })
            .HasPrincipalKey(order => new { order.Id, order.Currency })
            .OnDelete(DeleteBehavior.Restrict);

        // Conversion (T21): the order created from the quotation references it with (SourceQuotationId,
        // Currency), so both share one currency; the unique index allows at most one order per quotation.
        builder.HasMany<Order>().WithOne()
            .HasForeignKey(order => new { order.SourceQuotationId, order.Currency })
            .HasPrincipalKey(quotation => new { quotation.Id, quotation.Currency })
            .OnDelete(DeleteBehavior.Restrict);

        // The PDF row belongs to this quotation and carries its number: (PdfId, Id, Number) references
        // (Id, DocumentId, DocumentNumber). Both rows commit in the issuing transaction; neither changes later.
        builder.HasOne<DocumentPdf>().WithMany()
            .HasForeignKey(quotation => new { quotation.PdfId, quotation.Id, quotation.Number })
            .HasPrincipalKey(pdf => new { pdf.Id, pdf.DocumentId, pdf.DocumentNumber })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(quotation => quotation.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(quotation => quotation.IssuedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(quotation => quotation.Items).WithOne()
            .HasForeignKey(item => new { item.QuotationId, item.Currency })
            .HasPrincipalKey(quotation => new { quotation.Id, quotation.Currency })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class QuotationItemConfiguration : IEntityTypeConfiguration<QuotationItem>
{
    public void Configure(EntityTypeBuilder<QuotationItem> builder)
    {
        var permanentTeeth = string.Join(", ", FdiTeeth.Permanent);
        builder.ToTable("quotation_items", DbSchemas.Quotations, table =>
        {
            table.HasCheckConstraint("ck_quotation_items_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_quotation_items_line_number_positive", "\"LineNumber\" > 0");
            table.HasCheckConstraint("ck_quotation_items_quantity_positive", "\"Quantity\" > 0");
            table.HasCheckConstraint("ck_quotation_items_teeth", $"\"Teeth\" <@ ARRAY[{permanentTeeth}]::integer[] AND cardinality(\"Teeth\") <= 32");
            table.HasCheckConstraint("ck_quotation_items_arch", "\"Arch\" IS NULL OR \"Arch\" IN ('Upper', 'Lower', 'Both')");
            table.HasCheckConstraint("ck_quotation_items_price_source", "\"PriceSource\" IN ('Standard', 'Customer', 'Manual')");
            table.HasCheckConstraint(
                "ck_quotation_items_prices_not_negative",
                "\"UnitPrice\" >= 0 AND \"LineTotal\" >= 0 AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" >= 0) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" >= 0)");
            table.HasCheckConstraint(
                "ck_quotation_items_all_whole",
                "\"Currency\" <> 'ALL' OR (\"UnitPrice\" = trunc(\"UnitPrice\") AND \"LineTotal\" = trunc(\"LineTotal\")"
                + " AND (\"StandardPrice\" IS NULL OR \"StandardPrice\" = trunc(\"StandardPrice\")) AND (\"SuggestedPrice\" IS NULL OR \"SuggestedPrice\" = trunc(\"SuggestedPrice\")))");
            table.HasCheckConstraint(
                "ck_quotation_items_line_total",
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
        builder.Property(item => item.Shade).HasMaxLength(QuotationLimits.MaxShadeLength);
        builder.Property(item => item.StandardPrice).HasPrecision(18, 2);
        builder.Property(item => item.SuggestedPrice).HasPrecision(18, 2);
        builder.Property(item => item.UnitPrice).HasPrecision(18, 2);
        builder.Property(item => item.PriceSource).HasMaxLength(10).IsRequired();
        builder.Property(item => item.LineTotal).HasPrecision(18, 2);

        builder.HasIndex(item => new { item.QuotationId, item.LineNumber });
        builder.HasIndex(item => item.ProductId);
        builder.HasOne<Product>().WithMany().HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}
