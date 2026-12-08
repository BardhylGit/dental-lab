using DentalLab.Application.Audit;
using DentalLab.Application.Identity;
using DentalLab.Application.Settings;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Settings;

/// <summary>
/// Reads and changes the laboratory settings (T09). Every change is audited with the changed fields
/// (old and new values; these are business data, not personal data) and saved by one
/// <c>SaveChanges</c> together with its audit entry. A stale <c>version</c> is a 409.
/// </summary>
public sealed class SettingsService(DentalLabDbContext db, LogoStore logos, AuditLog audit, TimeProvider timeProvider)
{
    public async Task<LaboratorySettingsResponse> GetAsync(CancellationToken cancellationToken) =>
        ToResponse(await db.Set<LaboratorySettings>().AsNoTracking().SingleAsync(cancellationToken));

    public async Task<LaboratorySettingsResponse> UpdateAsync(UpdateLaboratorySettingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var settings = await db.Set<LaboratorySettings>().SingleAsync(cancellationToken);
        db.Entry(settings).Property(row => row.Version).OriginalValue = request.Version;

        var changes = new Dictionary<string, object?>();
        void Track<T>(string field, T current, T updated, Action<T> assign)
        {
            if (!EqualityComparer<T>.Default.Equals(current, updated))
            {
                changes[field] = AuditLog.Change(current, updated);
                assign(updated);
            }
        }

        var all = request.AllBankAccount;
        var eur = request.EurBankAccount;
        Track("name", settings.Name, request.Name.Trim(), value => settings.Name = value);
        Track("address", settings.Address, Clean(request.Address), value => settings.Address = value);
        Track("phone", settings.Phone, Clean(request.Phone), value => settings.Phone = value);
        Track("email", settings.Email, Clean(request.Email), value => settings.Email = value);
        Track("website", settings.Website, Clean(request.Website), value => settings.Website = value);
        Track("businessIdentifier", settings.BusinessIdentifier, Clean(request.BusinessIdentifier)?.ToUpperInvariant(), value => settings.BusinessIdentifier = value);
        Track("allBankName", settings.AllBankName, Clean(all?.BankName), value => settings.AllBankName = value);
        Track("allIban", settings.AllIban, BankFormats.NormalizeCode(all?.Iban), value => settings.AllIban = value);
        Track("allSwift", settings.AllSwift, BankFormats.NormalizeCode(all?.Swift), value => settings.AllSwift = value);
        Track("eurBankName", settings.EurBankName, Clean(eur?.BankName), value => settings.EurBankName = value);
        Track("eurIban", settings.EurIban, BankFormats.NormalizeCode(eur?.Iban), value => settings.EurIban = value);
        Track("eurSwift", settings.EurSwift, BankFormats.NormalizeCode(eur?.Swift), value => settings.EurSwift = value);
        Track("printPatientReferenceOnQuotations", settings.PrintPatientReferenceOnQuotations, request.PrintPatientReferenceOnQuotations, value => settings.PrintPatientReferenceOnQuotations = value);
        Track("printPatientReferenceOnInvoices", settings.PrintPatientReferenceOnInvoices, request.PrintPatientReferenceOnInvoices, value => settings.PrintPatientReferenceOnInvoices = value);

        // The row is always written with the client's version as the expected xmin, so a stale
        // version is a 409 even when nothing changed.
        db.Entry(settings).State = EntityState.Modified;
        audit.Add(AuditActions.SettingsUpdated, AuditEntityTypes.Settings, null, changes);
        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(cancellationToken);
    }

    /// <summary>
    /// Validates and stores a new logo, then points the settings at it. The previous file stays on
    /// disk (write-once). 400 for an unsupported or empty file; the caller enforces the size limit.
    /// </summary>
    public async Task<AdministrationResult<LaboratorySettingsResponse>> ReplaceLogoAsync(byte[] content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var image = LogoStore.Identify(content);
        if (content.Length == 0 || image is null)
        {
            return AdministrationResult.Invalid<LaboratorySettingsResponse>("file", "The logo must be a PNG or JPEG image.");
        }

        // The file is complete on disk before the database reference to it is saved.
        var stored = await logos.SaveAsync(content, image, cancellationToken);

        var settings = await db.Set<LaboratorySettings>().SingleAsync(cancellationToken);
        var previous = settings.LogoSha256;
        settings.LogoFileName = stored.FileName;
        settings.LogoContentType = stored.ContentType;
        settings.LogoSizeBytes = stored.SizeBytes;
        settings.LogoSha256 = stored.Sha256;
        settings.LogoUploadedAt = timeProvider.GetUtcNow().UtcDateTime;
        audit.Add(AuditActions.SettingsLogoChanged, AuditEntityTypes.Settings, null, new Dictionary<string, object?>
        {
            ["contentType"] = stored.ContentType,
            ["sizeBytes"] = stored.SizeBytes,
            ["sha256"] = AuditLog.Change(previous, stored.Sha256),
        });
        await db.SaveChangesAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return AdministrationResult.Ok(await GetAsync(cancellationToken));
    }

    /// <summary>Removes the logo from the settings. The file itself is kept (never deleted by the application).</summary>
    public async Task<LaboratorySettingsResponse> RemoveLogoAsync(CancellationToken cancellationToken)
    {
        var settings = await db.Set<LaboratorySettings>().SingleAsync(cancellationToken);
        if (settings.LogoFileName is not null)
        {
            audit.Add(AuditActions.SettingsLogoRemoved, AuditEntityTypes.Settings, null, new Dictionary<string, object?> { ["sha256"] = settings.LogoSha256 });
            settings.LogoFileName = null;
            settings.LogoContentType = null;
            settings.LogoSizeBytes = null;
            settings.LogoSha256 = null;
            settings.LogoUploadedAt = null;
            await db.SaveChangesAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();
        return await GetAsync(cancellationToken);
    }

    /// <summary>The current logo file, or null without a logo (or when its file is missing).</summary>
    public async Task<(Stream Content, string ContentType)?> OpenLogoAsync(CancellationToken cancellationToken)
    {
        var settings = await db.Set<LaboratorySettings>().AsNoTracking().SingleAsync(cancellationToken);
        if (settings.LogoFileName is null || !logos.IsConfigured)
        {
            return null;
        }

        var stream = logos.Open(settings.LogoFileName);
        return stream is null ? null : (stream, settings.LogoContentType ?? "application/octet-stream");
    }

    private static LaboratorySettingsResponse ToResponse(LaboratorySettings settings) => new(
        settings.Name,
        settings.Address,
        settings.Phone,
        settings.Email,
        settings.Website,
        settings.BusinessIdentifier,
        new BankAccountDetails(settings.AllBankName, settings.AllIban, settings.AllSwift),
        new BankAccountDetails(settings.EurBankName, settings.EurIban, settings.EurSwift),
        settings.PrintPatientReferenceOnQuotations,
        settings.PrintPatientReferenceOnInvoices,
        settings.LogoFileName is null
            ? null
            : new LogoInfo(settings.LogoContentType!, settings.LogoSizeBytes ?? 0, settings.LogoSha256!, settings.LogoUploadedAt ?? default),
        settings.Version);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
