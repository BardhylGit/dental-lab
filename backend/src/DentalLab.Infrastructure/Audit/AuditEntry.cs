using DentalLab.Application.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Audit;

/// <summary>
/// One audit-trail row (T09, ADR 0003): who did what to which entity, when, under which request, and
/// the values needed to understand the change. Rows are only ever inserted: the application has no
/// update or delete path, and a database trigger rejects <c>UPDATE</c>, <c>DELETE</c> and
/// <c>TRUNCATE</c> on the table.
/// </summary>
public sealed class AuditEntry
{
    public long Id { get; set; }

    /// <summary>UTC time of the event (<c>timestamptz</c>).</summary>
    public DateTime OccurredAt { get; set; }

    /// <summary>The acting user; null for anonymous events (failed login) and the bootstrap command.</summary>
    public Guid? ActorUserId { get; set; }

    /// <summary>The actor's user name at the time of the event.</summary>
    public string? ActorUserName { get; set; }

    /// <summary>One of <see cref="AuditActions"/>.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>One of <see cref="AuditEntityTypes"/>.</summary>
    public string EntityType { get; set; } = string.Empty;

    public string? EntityId { get; set; }

    public string? CorrelationId { get; set; }

    /// <summary>A JSON object (<c>jsonb</c>) with the necessary values only; never secrets.</summary>
    public string? Changes { get; set; }
}

/// <summary>The audit table in the audit schema, indexed for the audit screen's filters.</summary>
internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public const string TableName = "entries";
    public const int MaxCodeLength = 64;
    public const int MaxUserNameLength = 256;

    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable(TableName, DbSchemas.Audit);
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).UseIdentityAlwaysColumn();
        builder.Property(entry => entry.ActorUserName).HasMaxLength(MaxUserNameLength);
        builder.Property(entry => entry.Action).HasMaxLength(MaxCodeLength).IsRequired();
        builder.Property(entry => entry.EntityType).HasMaxLength(MaxCodeLength).IsRequired();
        builder.Property(entry => entry.EntityId).HasMaxLength(MaxCodeLength);
        builder.Property(entry => entry.CorrelationId).HasMaxLength(MaxCodeLength);
        builder.Property(entry => entry.Changes).HasColumnType("jsonb");

        // No foreign key to users: the trail must outlive any later change to the user rows.
        builder.HasIndex(entry => entry.OccurredAt);
        builder.HasIndex(entry => new { entry.EntityType, entry.EntityId });
        builder.HasIndex(entry => entry.ActorUserId);
        builder.HasIndex(entry => entry.Action);
    }
}
