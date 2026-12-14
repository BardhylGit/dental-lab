using DentalLab.Application.Orders;
using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Orders;

/// <summary>
/// A file attached to an order (T18, D018): metadata only; the content is a write-once file under
/// <c>{DataRoot}/files/attachments</c> with a server-generated name. Removal is logical
/// (<see cref="DeletedAt"/>): the record and the file are kept, and physical deletion is left to a
/// future maintenance job outside the backup window (ADR 0005).
/// </summary>
public sealed class OrderAttachment
{
    public Guid Id { get; set; }

    public Guid OrderId { get; set; }

    /// <summary>The cleaned client file name, for display and downloads only (never a path; never logged or audited).</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>The server-generated file name in the attachments folder (<c>{guid}.{ext}</c>); never exposed.</summary>
    public string StoredName { get; set; } = string.Empty;

    /// <summary>An <see cref="AttachmentFormats"/> value, validated from the content.</summary>
    public string Format { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    /// <summary>SHA-256 of the content (lowercase hex), computed while the upload was written.</summary>
    public string Sha256 { get; set; } = string.Empty;

    public DateTime UploadedAt { get; set; }

    public Guid UploadedByUserId { get; set; }

    public ApplicationUser? UploadedBy { get; set; }

    public DateTime? DeletedAt { get; set; }

    public Guid? DeletedByUserId { get; set; }
}

internal sealed class OrderAttachmentConfiguration : IEntityTypeConfiguration<OrderAttachment>
{
    public void Configure(EntityTypeBuilder<OrderAttachment> builder)
    {
        var formats = string.Join(", ", AttachmentFormats.All.Select(format => $"'{format}'"));
        builder.ToTable("order_attachments", DbSchemas.Orders, table =>
        {
            table.HasCheckConstraint("ck_order_attachments_format", $"\"Format\" IN ({formats})");
            table.HasCheckConstraint("ck_order_attachments_size_positive", "\"SizeBytes\" > 0");
            table.HasCheckConstraint("ck_order_attachments_sha256", "\"Sha256\" ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("ck_order_attachments_stored_name", "\"StoredName\" ~ '^[0-9a-f]{32}\\.(jpg|png|pdf|stl|ply|obj)$'");
            table.HasCheckConstraint("ck_order_attachments_deletion", "(\"DeletedAt\" IS NULL) = (\"DeletedByUserId\" IS NULL)");
        });
        builder.HasKey(attachment => attachment.Id);
        builder.Property(attachment => attachment.Id).ValueGeneratedNever();
        builder.Property(attachment => attachment.FileName).HasMaxLength(AttachmentFileNames.MaxLength).IsRequired();
        builder.Property(attachment => attachment.StoredName).HasMaxLength(40).IsRequired();
        builder.Property(attachment => attachment.Format).HasMaxLength(10).IsRequired();
        builder.Property(attachment => attachment.Sha256).HasMaxLength(64).IsFixedLength().IsRequired();

        builder.HasIndex(attachment => attachment.StoredName).IsUnique();
        builder.HasIndex(attachment => new { attachment.OrderId, attachment.UploadedAt });

        // Orders are never deleted; the restricting keys keep the history consistent.
        builder.HasOne<Order>().WithMany().HasForeignKey(attachment => attachment.OrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(attachment => attachment.UploadedBy).WithMany().HasForeignKey(attachment => attachment.UploadedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(attachment => attachment.DeletedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
