using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Documents;

/// <summary>
/// The last number given to one document type in one Europe/Tirane business year (D014, ADR 0004).
/// A row is created by the first document of the type and year.
/// </summary>
public sealed class DocumentSequence
{
    /// <summary>A <see cref="DocumentTypes"/> code (<c>ORD</c>, <c>QUO</c>, <c>INV</c>).</summary>
    public string DocumentType { get; set; } = string.Empty;

    public int Year { get; set; }

    public long LastNumber { get; set; }
}

/// <summary>
/// Allocates document numbers (T15; reused by quotations and invoices in T19, T20 and T23). Numbers are
/// unique and gap-free for committed documents: the increment happens inside the caller's document
/// transaction with a row lock that is held until it commits, so a rolled-back document consumes no
/// number, and numbers are never reused (cancelled documents keep theirs).
/// </summary>
/// <remarks>
/// One atomic statement (<c>INSERT … ON CONFLICT DO UPDATE … RETURNING</c>) both initializes a new
/// type/year row and increments an existing one: concurrent first documents of a year can't both create
/// it, and concurrent documents of the same type and year wait for each other on that row only. Other
/// types and years are independent. No PostgreSQL <c>SEQUENCE</c> (gaps on rollback), no <c>MAX + 1</c>,
/// no in-memory counter, no separate transaction.
/// </remarks>
public sealed class DocumentNumberAllocator(DentalLabDbContext db, TimeProvider timeProvider)
{
    /// <summary>The next number of <paramref name="documentType"/> in today's business year, for example <c>ORD-2026-00042</c>.</summary>
    /// <exception cref="ArgumentException">For an unknown document type.</exception>
    /// <exception cref="InvalidOperationException">When called outside a database transaction.</exception>
    public async Task<string> AllocateAsync(string documentType, CancellationToken cancellationToken)
    {
        if (!DocumentTypes.IsDefined(documentType))
        {
            throw new ArgumentException($"Unknown document type '{documentType}'.", nameof(documentType));
        }

        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Document numbers are allocated only inside the document's own transaction.");
        }

        var year = BusinessCalendar.Today(timeProvider).Year;
        var numbers = await db.Database.SqlQuery<long>(
            $"""
            INSERT INTO documents.document_sequences ("DocumentType", "Year", "LastNumber")
            VALUES ({documentType}, {year}, 1)
            ON CONFLICT ("DocumentType", "Year") DO UPDATE SET "LastNumber" = document_sequences."LastNumber" + 1
            RETURNING "LastNumber" AS "Value"
            """).ToListAsync(cancellationToken);

        return DocumentNumbers.Format(documentType, year, numbers.Single());
    }
}

internal sealed class DocumentSequenceConfiguration : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> builder)
    {
        builder.ToTable("document_sequences", DbSchemas.Documents, table =>
        {
            table.HasCheckConstraint("ck_document_sequences_type", "\"DocumentType\" IN ('ORD', 'QUO', 'INV')");
            table.HasCheckConstraint("ck_document_sequences_year", "\"Year\" BETWEEN 2000 AND 9999");
            table.HasCheckConstraint("ck_document_sequences_last_number_positive", "\"LastNumber\" > 0");
        });
        builder.HasKey(sequence => new { sequence.DocumentType, sequence.Year });
        builder.Property(sequence => sequence.DocumentType).HasMaxLength(3).IsFixedLength();
    }
}
