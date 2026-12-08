using System.Text.RegularExpressions;
using DentalLab.Domain.Common;
using FluentValidation;

namespace DentalLab.Application.Customers;

// ---- Customers ----------------------------------------------------------------------------------

/// <summary>Filters for <c>GET /api/customers</c> (bound from the query string next to the paging parameters).</summary>
public sealed record CustomerListFilter
{
    /// <summary>
    /// Case-insensitive "contains" match on the name, business identifier (NIPT), phone, email or the
    /// name of one of the customer's dentist contacts.
    /// </summary>
    public string? Search { get; init; }

    public bool? IsActive { get; init; }

    /// <summary>Only customers with this default currency (<c>ALL</c> or <c>EUR</c>).</summary>
    public string? Currency { get; init; }
}

/// <summary>A customer in the list (<c>GET /api/customers</c>).</summary>
public sealed record CustomerSummaryResponse(
    Guid Id,
    string Name,
    string? BusinessIdentifier,
    string? Phone,
    string? Email,
    string DefaultCurrency,
    bool IsActive,
    int DentistCount);

/// <summary>
/// A customer (<c>GET /api/customers/{id}</c>), the billing party (D001): a clinic or an independent
/// dentist, with its dentist contacts. <see cref="Version"/> is the optimistic-concurrency token.
/// </summary>
public sealed record CustomerResponse(
    Guid Id,
    string Name,
    string? BusinessIdentifier,
    string? Phone,
    string? Email,
    string? Address,
    string DefaultCurrency,
    bool IsActive,
    IReadOnlyList<DentistResponse> Dentists,
    uint Version);

/// <summary><c>POST /api/customers</c>. New customers are active.</summary>
public sealed record CreateCustomerRequest(
    string Name,
    string? BusinessIdentifier,
    string? Phone,
    string? Email,
    string? Address,
    string DefaultCurrency);

/// <summary><c>PUT /api/customers/{id}</c>: replaces every field, including <see cref="IsActive"/>.</summary>
public sealed record UpdateCustomerRequest(
    string Name,
    string? BusinessIdentifier,
    string? Phone,
    string? Email,
    string? Address,
    string DefaultCurrency,
    bool IsActive,
    uint Version);

// ---- Dentist contacts -----------------------------------------------------------------------------

/// <summary>
/// A dentist contact of a customer (<c>/api/customers/{customerId}/dentists</c>). Dentists are not
/// billing parties: they have no prices, balances or documents of their own (D001).
/// </summary>
public sealed record DentistResponse(
    Guid Id,
    Guid CustomerId,
    string FullName,
    string? Phone,
    string? Email,
    bool IsActive,
    uint Version);

/// <summary><c>POST /api/customers/{customerId}/dentists</c>. New contacts are active.</summary>
public sealed record CreateDentistRequest(string FullName, string? Phone, string? Email);

/// <summary><c>PUT /api/customers/{customerId}/dentists/{dentistId}</c>: replaces every field.</summary>
public sealed record UpdateDentistRequest(string FullName, string? Phone, string? Email, bool IsActive, uint Version);

// ---- Rules, limits and error codes --------------------------------------------------------------------

public static class CustomerLimits
{
    public const int MaxNameLength = 200;
    public const int MaxBusinessIdentifierLength = 20;
    public const int MaxPhoneLength = 50;
    public const int MaxEmailLength = 256;
    public const int MaxAddressLength = 500;
    public const int MaxDentistNameLength = 200;
    public const int MaxSearchLength = 100;
}

/// <summary>Stable error codes of the customer module (returned as ProblemDetails <c>code</c>).</summary>
public static class CustomerErrorCodes
{
    /// <summary>409: another customer already has this business identifier (NIPT).</summary>
    public const string BusinessIdentifierTaken = "customer_business_identifier_taken";

    /// <summary>409: the customer is referenced by other records (documents, orders) and can't be deleted; deactivate it instead.</summary>
    public const string CustomerHasHistory = "customer_has_history";

    /// <summary>409: the dentist contact is referenced by other records and can't be deleted; deactivate it instead.</summary>
    public const string DentistHasHistory = "dentist_has_history";

    /// <summary>409: an inactive customer can't be used on a new document.</summary>
    public const string CustomerInactive = "customer_inactive";

    /// <summary>409: an inactive dentist contact can't be used on a new document.</summary>
    public const string DentistInactive = "dentist_inactive";
}

/// <summary>Normalisation shared by validation and storage.</summary>
public static partial class CustomerFormats
{
    /// <summary>The business identifier (NIPT) without surrounding spaces, upper case; null when blank.</summary>
    public static string? NormalizeBusinessIdentifier(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    public static bool IsValidBusinessIdentifier(string? value)
    {
        var normalized = NormalizeBusinessIdentifier(value);
        return normalized is null || BusinessIdentifierShape().IsMatch(normalized);
    }

    internal static bool NotBlank(string? value) => value is null || value.Trim().Length > 0;

    [GeneratedRegex("^[A-Z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BusinessIdentifierShape();
}

public sealed class CustomerListFilterValidator : AbstractValidator<CustomerListFilter>
{
    public CustomerListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(CustomerLimits.MaxSearchLength);
        RuleFor(filter => filter.Currency).Must(Currencies.IsSupported).When(filter => filter.Currency is not null)
            .WithMessage(CustomerMessages.Currency);
    }
}

public sealed class CreateCustomerRequestValidator : AbstractValidator<CreateCustomerRequest>
{
    public CreateCustomerRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(CustomerLimits.MaxNameLength)
            .Must(CustomerFormats.NotBlank).WithMessage(CustomerMessages.NameBlank);
        RuleFor(request => request.BusinessIdentifier).MaximumLength(CustomerLimits.MaxBusinessIdentifierLength)
            .Must(CustomerFormats.IsValidBusinessIdentifier).WithMessage(CustomerMessages.BusinessIdentifier);
        RuleFor(request => request.Phone).MaximumLength(CustomerLimits.MaxPhoneLength);
        RuleFor(request => request.Email).MaximumLength(CustomerLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrWhiteSpace(request.Email));
        RuleFor(request => request.Address).MaximumLength(CustomerLimits.MaxAddressLength);
        RuleFor(request => request.DefaultCurrency).Must(Currencies.IsSupported).WithMessage(CustomerMessages.Currency);
    }
}

public sealed class UpdateCustomerRequestValidator : AbstractValidator<UpdateCustomerRequest>
{
    public UpdateCustomerRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(CustomerLimits.MaxNameLength)
            .Must(CustomerFormats.NotBlank).WithMessage(CustomerMessages.NameBlank);
        RuleFor(request => request.BusinessIdentifier).MaximumLength(CustomerLimits.MaxBusinessIdentifierLength)
            .Must(CustomerFormats.IsValidBusinessIdentifier).WithMessage(CustomerMessages.BusinessIdentifier);
        RuleFor(request => request.Phone).MaximumLength(CustomerLimits.MaxPhoneLength);
        RuleFor(request => request.Email).MaximumLength(CustomerLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrWhiteSpace(request.Email));
        RuleFor(request => request.Address).MaximumLength(CustomerLimits.MaxAddressLength);
        RuleFor(request => request.DefaultCurrency).Must(Currencies.IsSupported).WithMessage(CustomerMessages.Currency);
    }
}

public sealed class CreateDentistRequestValidator : AbstractValidator<CreateDentistRequest>
{
    public CreateDentistRequestValidator()
    {
        RuleFor(request => request.FullName).NotEmpty().MaximumLength(CustomerLimits.MaxDentistNameLength)
            .Must(CustomerFormats.NotBlank).WithMessage(CustomerMessages.NameBlank);
        RuleFor(request => request.Phone).MaximumLength(CustomerLimits.MaxPhoneLength);
        RuleFor(request => request.Email).MaximumLength(CustomerLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrWhiteSpace(request.Email));
    }
}

public sealed class UpdateDentistRequestValidator : AbstractValidator<UpdateDentistRequest>
{
    public UpdateDentistRequestValidator()
    {
        RuleFor(request => request.FullName).NotEmpty().MaximumLength(CustomerLimits.MaxDentistNameLength)
            .Must(CustomerFormats.NotBlank).WithMessage(CustomerMessages.NameBlank);
        RuleFor(request => request.Phone).MaximumLength(CustomerLimits.MaxPhoneLength);
        RuleFor(request => request.Email).MaximumLength(CustomerLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrWhiteSpace(request.Email));
    }
}

internal static class CustomerMessages
{
    public const string NameBlank = "The name must not be blank.";
    public const string BusinessIdentifier = "The business identifier may contain only letters and digits.";
    public const string Currency = "The currency must be ALL or EUR.";
}
