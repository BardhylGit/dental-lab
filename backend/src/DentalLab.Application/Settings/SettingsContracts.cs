using System.Numerics;
using System.Text.RegularExpressions;
using FluentValidation;

namespace DentalLab.Application.Settings;

/// <summary>Optional bank account details for one currency (D015), printed on quotations and invoices.</summary>
public sealed record BankAccountDetails(string? BankName, string? Iban, string? Swift);

/// <summary>Metadata of the stored laboratory logo. The file itself is served by <c>GET /api/settings/logo</c>.</summary>
public sealed record LogoInfo(string ContentType, long SizeBytes, string Sha256, DateTime UploadedAt);

/// <summary>
/// The laboratory settings (<c>GET /api/settings</c>, T09): identification and contact data, the
/// optional business identifier (NIPT), optional ALL and EUR bank accounts and the two independent
/// patient-reference print settings (D002). <see cref="Version"/> is the optimistic-concurrency token.
/// </summary>
public sealed record LaboratorySettingsResponse(
    string Name,
    string? Address,
    string? Phone,
    string? Email,
    string? Website,
    string? BusinessIdentifier,
    BankAccountDetails AllBankAccount,
    BankAccountDetails EurBankAccount,
    bool PrintPatientReferenceOnQuotations,
    bool PrintPatientReferenceOnInvoices,
    LogoInfo? Logo,
    uint Version);

/// <summary><c>PUT /api/settings</c>: replaces every field (the logo has its own endpoints).</summary>
public sealed record UpdateLaboratorySettingsRequest(
    string Name,
    string? Address,
    string? Phone,
    string? Email,
    string? Website,
    string? BusinessIdentifier,
    BankAccountDetails? AllBankAccount,
    BankAccountDetails? EurBankAccount,
    bool PrintPatientReferenceOnQuotations,
    bool PrintPatientReferenceOnInvoices,
    uint Version);

/// <summary>Field limits of the laboratory settings.</summary>
public static class SettingsLimits
{
    public const int MaxNameLength = 200;
    public const int MaxAddressLength = 500;
    public const int MaxPhoneLength = 50;
    public const int MaxEmailLength = 256;
    public const int MaxWebsiteLength = 200;
    public const int MaxBusinessIdentifierLength = 20;
    public const int MaxBankNameLength = 100;
    public const int MaxIbanLength = 34;
    public const int MaxSwiftLength = 11;

    /// <summary>Largest accepted logo file (1 MiB).</summary>
    public const long MaxLogoBytes = 1024 * 1024;

    /// <summary>Request limit of the logo upload: the file plus multipart overhead.</summary>
    public const long MaxLogoRequestBytes = MaxLogoBytes + (64 * 1024);
}

/// <summary>Normalisation shared by validation and storage (upper case, no spaces).</summary>
public static partial class BankFormats
{
    public static string? NormalizeCode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : WhiteSpace().Replace(value, string.Empty).ToUpperInvariant();

    /// <summary>ISO 13616 structure and the mod-97 check digits.</summary>
    public static bool IsValidIban(string? value)
    {
        var iban = NormalizeCode(value);
        if (iban is null)
        {
            return true;
        }

        if (iban.Length is < 15 or > SettingsLimits.MaxIbanLength || !IbanShape().IsMatch(iban))
        {
            return false;
        }

        var rearranged = string.Concat(iban.AsSpan(4), iban.AsSpan(0, 4));
        var digits = string.Concat(rearranged.Select(character => char.IsLetter(character)
            ? (character - 'A' + 10).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : character.ToString()));
        return BigInteger.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) % 97 == 1;
    }

    public static bool IsValidSwift(string? value)
    {
        var swift = NormalizeCode(value);
        return swift is null || SwiftShape().IsMatch(swift);
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhiteSpace();

    [GeneratedRegex("^[A-Z]{2}[0-9]{2}[A-Z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex IbanShape();

    [GeneratedRegex("^[A-Z]{6}[A-Z0-9]{2}([A-Z0-9]{3})?$", RegexOptions.CultureInvariant)]
    private static partial Regex SwiftShape();
}

public sealed partial class UpdateLaboratorySettingsRequestValidator : AbstractValidator<UpdateLaboratorySettingsRequest>
{
    public UpdateLaboratorySettingsRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(SettingsLimits.MaxNameLength)
            .Must(value => value is null || value.Trim().Length > 0).WithMessage("The name must not be blank.");
        RuleFor(request => request.Address).MaximumLength(SettingsLimits.MaxAddressLength);
        RuleFor(request => request.Phone).MaximumLength(SettingsLimits.MaxPhoneLength);
        RuleFor(request => request.Email).MaximumLength(SettingsLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrWhiteSpace(request.Email));
        RuleFor(request => request.Website).MaximumLength(SettingsLimits.MaxWebsiteLength);
        RuleFor(request => request.BusinessIdentifier).MaximumLength(SettingsLimits.MaxBusinessIdentifierLength)
            .Matches(BusinessIdentifierShape()).When(request => !string.IsNullOrWhiteSpace(request.BusinessIdentifier))
            .WithMessage("The business identifier may contain only letters and digits.");
        RuleFor(request => request.AllBankAccount!).SetValidator(new BankAccountDetailsValidator()).When(request => request.AllBankAccount is not null);
        RuleFor(request => request.EurBankAccount!).SetValidator(new BankAccountDetailsValidator()).When(request => request.EurBankAccount is not null);
    }

    [GeneratedRegex("^[A-Za-z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BusinessIdentifierShape();
}

public sealed class BankAccountDetailsValidator : AbstractValidator<BankAccountDetails>
{
    public BankAccountDetailsValidator()
    {
        RuleFor(account => account.BankName).MaximumLength(SettingsLimits.MaxBankNameLength);
        RuleFor(account => account.Iban).Must(BankFormats.IsValidIban).WithMessage("The IBAN is not valid.");
        RuleFor(account => account.Swift).Must(BankFormats.IsValidSwift).WithMessage("The SWIFT/BIC code is not valid.");
        RuleFor(account => account.Iban).NotEmpty()
            .When(account => !string.IsNullOrWhiteSpace(account.BankName) || !string.IsNullOrWhiteSpace(account.Swift))
            .WithMessage("A bank account needs an IBAN.");
    }
}
