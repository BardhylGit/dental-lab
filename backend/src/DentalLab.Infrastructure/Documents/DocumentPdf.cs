using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Documents;

/// <summary>
/// The PDF of one issued quotation or invoice (T19, ADR 0004): its immutable rendering snapshot and
/// template version, written by the issuing transaction, and its generation state. The row is
/// <b>Pending</b> until the file is published and recorded (<see cref="StoredName"/> set), then
/// <b>Generated</b> for good. A database trigger rejects deleting rows and changing the snapshot,
/// identity or a recorded file.
/// </summary>
/// <remarks>
/// Generation is coordinated by a persistent claim (<see cref="ClaimToken"/> until
/// <see cref="ClaimedUntil"/>), taken and released by short single statements; no transaction or row
/// lock is held while rendering, and an expired claim can be taken again after a crash or recycle.
/// </remarks>
public sealed class DocumentPdf
{
    public Guid Id { get; set; }

    /// <summary><c>QUO</c> or <c>INV</c>.</summary>
    public string DocumentType { get; set; } = string.Empty;

    /// <summary>The quotation or invoice (tables of T20/T23); one PDF per document.</summary>
    public Guid DocumentId { get; set; }

    public string DocumentNumber { get; set; } = string.Empty;

    public int TemplateVersion { get; set; }

    /// <summary>The <c>DocumentSnapshot</c> as JSON (<c>jsonb</c>).</summary>
    public string Snapshot { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    /// <summary><c>{Id:N}.pdf</c> under <c>{DataRoot}/files/documents</c>, once generated.</summary>
    public string? StoredName { get; set; }

    public string? Sha256 { get; set; }

    public long? SizeBytes { get; set; }

    public DateTime? GeneratedAt { get; set; }

    /// <summary>Generation attempts started (claims taken).</summary>
    public int Attempts { get; set; }

    public Guid? ClaimToken { get; set; }

    public DateTime? ClaimedUntil { get; set; }

    /// <summary>After a failure, the background recovery waits until then (on-demand generation doesn't).</summary>
    public DateTime? RetryAfter { get; set; }

    /// <summary>A stable reason code of the last failure (never document content).</summary>
    public string? LastFailure { get; set; }

    public uint Version { get; set; }
}

internal sealed class DocumentPdfConfiguration : IEntityTypeConfiguration<DocumentPdf>
{
    public const int MaxFailureLength = 50;

    public void Configure(EntityTypeBuilder<DocumentPdf> builder)
    {
        builder.ToTable("document_pdfs", DbSchemas.Documents, table =>
        {
            table.HasCheckConstraint("ck_document_pdfs_type", "\"DocumentType\" IN ('QUO', 'INV')");
            table.HasCheckConstraint("ck_document_pdfs_number", "\"DocumentNumber\" ~ ('^' || \"DocumentType\" || '-[0-9]{4}-[0-9]{5,}$')");
            table.HasCheckConstraint("ck_document_pdfs_template_version", "\"TemplateVersion\" > 0");
            table.HasCheckConstraint("ck_document_pdfs_attempts", "\"Attempts\" >= 0");
            table.HasCheckConstraint(
                "ck_document_pdfs_file",
                "(\"StoredName\" IS NULL AND \"Sha256\" IS NULL AND \"SizeBytes\" IS NULL AND \"GeneratedAt\" IS NULL)"
                + " OR (\"StoredName\" ~ '^[0-9a-f]{32}\\.pdf$' AND \"Sha256\" ~ '^[0-9a-f]{64}$' AND \"SizeBytes\" > 0 AND \"GeneratedAt\" IS NOT NULL)");
            table.HasCheckConstraint("ck_document_pdfs_claim", "(\"ClaimToken\" IS NULL) = (\"ClaimedUntil\" IS NULL)");
        });

        builder.HasKey(pdf => pdf.Id);
        builder.Property(pdf => pdf.DocumentType).HasMaxLength(3).IsFixedLength();
        builder.Property(pdf => pdf.DocumentNumber).HasMaxLength(20);
        builder.Property(pdf => pdf.Snapshot).HasColumnType("jsonb");
        builder.Property(pdf => pdf.StoredName).HasMaxLength(40);
        builder.Property(pdf => pdf.Sha256).HasMaxLength(64);
        builder.Property(pdf => pdf.LastFailure).HasMaxLength(MaxFailureLength);
        builder.Property(pdf => pdf.Version).IsRowVersion();

        builder.HasIndex(pdf => new { pdf.DocumentType, pdf.DocumentId }).IsUnique();
        builder.HasIndex(pdf => pdf.DocumentNumber).IsUnique();
        builder.HasIndex(pdf => pdf.StoredName).IsUnique();
        builder.HasIndex(pdf => pdf.CreatedAt).HasFilter("\"StoredName\" IS NULL"); // pending PDFs for recovery
    }
}
