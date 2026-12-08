using DentalLab.Application.Settings;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DentalLab.Infrastructure.Settings;

/// <summary>
/// The laboratory's business settings (T09): one row only (<see cref="SingletonId"/>, enforced by a
/// check constraint), created by the migration. Infrastructure configuration (paths, connection
/// strings, hosts) never lives here.
/// </summary>
public sealed class LaboratorySettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    public string Name { get; set; } = string.Empty;

    public string? Address { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Website { get; set; }

    /// <summary>Optional business identifier (NIPT).</summary>
    public string? BusinessIdentifier { get; set; }

    public string? AllBankName { get; set; }

    public string? AllIban { get; set; }

    public string? AllSwift { get; set; }

    public string? EurBankName { get; set; }

    public string? EurIban { get; set; }

    public string? EurSwift { get; set; }

    /// <summary>Print the patient reference on quotation PDFs (D002). Off by default.</summary>
    public bool PrintPatientReferenceOnQuotations { get; set; }

    /// <summary>Print the patient reference on invoice PDFs (D002). Off by default.</summary>
    public bool PrintPatientReferenceOnInvoices { get; set; }

    /// <summary>Server-generated file name under <c>{DataRoot}/files/settings</c>; null without a logo.</summary>
    public string? LogoFileName { get; set; }

    public string? LogoContentType { get; set; }

    public long? LogoSizeBytes { get; set; }

    /// <summary>SHA-256 of the logo file (lower-case hex).</summary>
    public string? LogoSha256 { get; set; }

    public DateTime? LogoUploadedAt { get; set; }

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }
}

internal sealed class LaboratorySettingsConfiguration : IEntityTypeConfiguration<LaboratorySettings>
{
    public const int MaxFileNameLength = 100;
    public const int MaxContentTypeLength = 50;

    public void Configure(EntityTypeBuilder<LaboratorySettings> builder)
    {
        builder.ToTable("laboratory_settings", DbSchemas.Settings, table =>
            table.HasCheckConstraint("ck_laboratory_settings_singleton", $"\"Id\" = {LaboratorySettings.SingletonId}"));
        builder.HasKey(settings => settings.Id);
        builder.Property(settings => settings.Id).ValueGeneratedNever();
        builder.Property(settings => settings.Name).HasMaxLength(SettingsLimits.MaxNameLength).IsRequired();
        builder.Property(settings => settings.Address).HasMaxLength(SettingsLimits.MaxAddressLength);
        builder.Property(settings => settings.Phone).HasMaxLength(SettingsLimits.MaxPhoneLength);
        builder.Property(settings => settings.Email).HasMaxLength(SettingsLimits.MaxEmailLength);
        builder.Property(settings => settings.Website).HasMaxLength(SettingsLimits.MaxWebsiteLength);
        builder.Property(settings => settings.BusinessIdentifier).HasMaxLength(SettingsLimits.MaxBusinessIdentifierLength);
        builder.Property(settings => settings.AllBankName).HasMaxLength(SettingsLimits.MaxBankNameLength);
        builder.Property(settings => settings.AllIban).HasMaxLength(SettingsLimits.MaxIbanLength);
        builder.Property(settings => settings.AllSwift).HasMaxLength(SettingsLimits.MaxSwiftLength);
        builder.Property(settings => settings.EurBankName).HasMaxLength(SettingsLimits.MaxBankNameLength);
        builder.Property(settings => settings.EurIban).HasMaxLength(SettingsLimits.MaxIbanLength);
        builder.Property(settings => settings.EurSwift).HasMaxLength(SettingsLimits.MaxSwiftLength);
        builder.Property(settings => settings.LogoFileName).HasMaxLength(MaxFileNameLength);
        builder.Property(settings => settings.LogoContentType).HasMaxLength(MaxContentTypeLength);
        builder.Property(settings => settings.LogoSha256).HasMaxLength(64);
        builder.Property(settings => settings.Version).IsRowVersion();

        builder.HasData(new LaboratorySettings { Id = LaboratorySettings.SingletonId, Name = string.Empty });
    }
}
