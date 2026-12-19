using DentalLab.Application.Billing;
using DentalLab.Domain.Billing;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Billing;

/// <summary>
/// A payment (T26, D016): money received from one customer in one currency, allocated in full to issued
/// invoices of that customer and currency (<see cref="Allocations"/>; their sum equals <see cref="Amount"/>).
/// Recorded idempotently; corrected only by reversal (<see cref="PaymentStatuses.Reversed"/>, reason and
/// audit), never edited or deleted (database triggers refuse it).
/// </summary>
public sealed class Payment
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public string Currency { get; set; } = string.Empty;

    /// <summary>Positive, at the currency's scale.</summary>
    public decimal Amount { get; set; }

    /// <summary>A <see cref="PaymentMethods"/> value.</summary>
    public string Method { get; set; } = PaymentMethods.Cash;

    /// <summary>The Europe/Tirane business date the money was received (today or earlier).</summary>
    public DateOnly PaymentDate { get; set; }

    public string? Reference { get; set; }

    public string? Notes { get; set; }

    /// <summary>A <see cref="PaymentStatuses"/> value. Allocations follow it through the database (see <see cref="PaymentAllocation.PaymentStatus"/>).</summary>
    public string Status { get; set; } = PaymentStatuses.Active;

    public DateTime CreatedAt { get; set; }

    public Guid CreatedByUserId { get; set; }

    /// <summary>The client's <c>Idempotency-Key</c> of the recording request (unique).</summary>
    public Guid IdempotencyKey { get; set; }

    /// <summary>SHA-256 (hex) of the normalized recording request, to tell a retry from another request.</summary>
    public string RequestFingerprint { get; set; } = string.Empty;

    public DateTime? ReversedAt { get; set; }

    public Guid? ReversedByUserId { get; set; }

    public string? ReversalReason { get; set; }

    /// <summary>Optimistic-concurrency token (<c>xmin</c>).</summary>
    public uint Version { get; set; }

    public List<PaymentAllocation> Allocations { get; } = [];
}

/// <summary>
/// The part of a payment that settles one invoice. Immutable. <see cref="PaymentStatus"/> and
/// <see cref="InvoiceStatus"/> are copies kept equal by the database (foreign keys with
/// <c>ON UPDATE CASCADE</c> to <c>(Id, Status)</c> of the payment and of the invoice); a check refuses an
/// active allocation on an invoice that isn't issued, so an invoice with active allocations can't be
/// cancelled and an allocation can't be added to a draft or cancelled invoice.
/// </summary>
public sealed class PaymentAllocation
{
    public Guid PaymentId { get; set; }

    public Guid InvoiceId { get; set; }

    public Invoice? Invoice { get; set; }

    /// <summary>The payment's (and the invoice's) customer.</summary>
    public Guid CustomerId { get; set; }

    /// <summary>The payment's (and the invoice's) currency.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>Positive, at the currency's scale.</summary>
    public decimal Amount { get; set; }

    /// <summary>Written as <c>Active</c>; afterwards maintained by the database from the payment row.</summary>
    public string PaymentStatus { get; set; } = PaymentStatuses.Active;

    /// <summary>Written as <c>Issued</c>; afterwards maintained by the database from the invoice row.</summary>
    public string InvoiceStatus { get; set; } = InvoiceStatuses.Issued;
}

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    /// <summary>The unique index on the recording idempotency key.</summary>
    public const string IdempotencyIndexName = "IX_payments_IdempotencyKey";

    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.ToTable("payments", DbSchemas.Billing, table =>
        {
            table.HasCheckConstraint("ck_payments_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_payments_amount_positive", "\"Amount\" > 0");
            table.HasCheckConstraint("ck_payments_amount_all_whole", "\"Currency\" <> 'ALL' OR \"Amount\" = trunc(\"Amount\")");
            table.HasCheckConstraint("ck_payments_method", "\"Method\" IN ('Cash', 'BankTransfer', 'Other')");
            table.HasCheckConstraint("ck_payments_status", "\"Status\" IN ('Active', 'Reversed')");
            table.HasCheckConstraint("ck_payments_fingerprint", "\"RequestFingerprint\" ~ '^[0-9a-f]{64}$'");

            // A reversal sets time, user and reason together; an active payment has none of them.
            table.HasCheckConstraint(
                "ck_payments_reversal_fields",
                "(\"Status\" = 'Reversed') = (\"ReversedAt\" IS NOT NULL) AND (\"Status\" = 'Reversed') = (\"ReversedByUserId\" IS NOT NULL)"
                + " AND (\"Status\" = 'Reversed') = (\"ReversalReason\" IS NOT NULL)");
        });
        builder.HasKey(payment => payment.Id);
        builder.Property(payment => payment.Id).ValueGeneratedNever();
        builder.Property(payment => payment.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(payment => payment.Amount).HasPrecision(18, 2);
        builder.Property(payment => payment.Method).HasMaxLength(20).IsRequired();
        builder.Property(payment => payment.Reference).HasMaxLength(PaymentLimits.MaxReferenceLength);
        builder.Property(payment => payment.Notes).HasMaxLength(PaymentLimits.MaxNotesLength);
        builder.Property(payment => payment.Status).HasMaxLength(20).IsRequired();
        builder.Property(payment => payment.RequestFingerprint).HasMaxLength(64).IsFixedLength().IsRequired();
        builder.Property(payment => payment.ReversalReason).HasMaxLength(PaymentLimits.MaxReasonLength);
        builder.Property(payment => payment.Version).IsRowVersion();

        builder.HasIndex(payment => payment.IdempotencyKey, IdempotencyIndexName).IsUnique();
        builder.HasIndex(payment => new { payment.CustomerId, payment.PaymentDate });
        builder.HasIndex(payment => payment.PaymentDate);
        builder.HasIndex(payment => payment.Status);

        // Allocations reference (Id, CustomerId, Currency): one customer and one currency per payment.
        // The unique (Id, Status) the allocations follow is created by the migration (EF can't modify key values).
        builder.HasAlternateKey(payment => new { payment.Id, payment.CustomerId, payment.Currency });

        builder.HasOne(payment => payment.Customer).WithMany().HasForeignKey(payment => payment.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(payment => payment.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(payment => payment.ReversedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(payment => payment.Allocations).WithOne()
            .HasForeignKey(allocation => new { allocation.PaymentId, allocation.CustomerId, allocation.Currency })
            .HasPrincipalKey(payment => new { payment.Id, payment.CustomerId, payment.Currency })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PaymentAllocationConfiguration : IEntityTypeConfiguration<PaymentAllocation>
{
    /// <summary>An active allocation only on an issued invoice (also refuses cancelling an invoice with active allocations).</summary>
    public const string ActiveInvoiceIssuedConstraintName = "ck_payment_allocations_active_invoice_issued";

    /// <summary>Raised by the insert trigger when the active allocations of an invoice would exceed its total.</summary>
    public const string WithinTotalConstraintName = "ck_payment_allocations_within_invoice_total";

    public void Configure(EntityTypeBuilder<PaymentAllocation> builder)
    {
        builder.ToTable("payment_allocations", DbSchemas.Billing, table =>
        {
            table.HasCheckConstraint("ck_payment_allocations_currency", "\"Currency\" IN ('ALL', 'EUR')");
            table.HasCheckConstraint("ck_payment_allocations_amount_positive", "\"Amount\" > 0");
            table.HasCheckConstraint("ck_payment_allocations_amount_all_whole", "\"Currency\" <> 'ALL' OR \"Amount\" = trunc(\"Amount\")");
            table.HasCheckConstraint("ck_payment_allocations_payment_status", "\"PaymentStatus\" IN ('Active', 'Reversed')");
            table.HasCheckConstraint("ck_payment_allocations_invoice_status", "\"InvoiceStatus\" IN ('Draft', 'Issued', 'Cancelled')");
            table.HasCheckConstraint(ActiveInvoiceIssuedConstraintName, "\"PaymentStatus\" <> 'Active' OR \"InvoiceStatus\" = 'Issued'");
        });
        builder.HasKey(allocation => new { allocation.PaymentId, allocation.InvoiceId });
        builder.Property(allocation => allocation.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
        builder.Property(allocation => allocation.Amount).HasPrecision(18, 2);
        builder.Property(allocation => allocation.PaymentStatus).HasMaxLength(20).IsRequired();
        builder.Property(allocation => allocation.InvoiceStatus).HasMaxLength(20).IsRequired();

        builder.HasIndex(allocation => new { allocation.InvoiceId, allocation.PaymentStatus });

        // The invoice has the payment's customer and currency: the foreign key is (InvoiceId, CustomerId, Currency).
        builder.HasOne(allocation => allocation.Invoice).WithMany()
            .HasForeignKey(allocation => new { allocation.InvoiceId, allocation.CustomerId, allocation.Currency })
            .HasPrincipalKey(invoice => new { invoice.Id, invoice.CustomerId, invoice.Currency })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
