using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DentalLab.Domain.Common;
using FluentValidation;

namespace DentalLab.Application.Catalog;

// ---- Categories ---------------------------------------------------------------------------------

/// <summary>A product category (<c>GET /api/product-categories</c>). <see cref="Version"/> is the optimistic-concurrency token.</summary>
public sealed record ProductCategoryResponse(Guid Id, string Name, int ProductCount, uint Version);

/// <summary><c>POST /api/product-categories</c>.</summary>
public sealed record CreateProductCategoryRequest(string Name);

/// <summary><c>PUT /api/product-categories/{id}</c>.</summary>
public sealed record UpdateProductCategoryRequest(string Name, uint Version);

// ---- Products -----------------------------------------------------------------------------------

/// <summary>A category as referenced by a product.</summary>
public sealed record CategoryReference(Guid Id, string Name);

/// <summary>
/// The standard prices of a product (D007, T12): one independent amount per currency, never
/// converted. A null amount means "no price in this currency", which is different from a price of
/// zero: a missing price is never treated as zero.
/// </summary>
public sealed record StandardPrices(decimal? All, decimal? Eur);

/// <summary>Filters for <c>GET /api/products</c> (bound from the query string next to the paging parameters).</summary>
public sealed record ProductListFilter
{
    /// <summary>Case-insensitive "contains" match on the code or name.</summary>
    public string? Search { get; init; }

    public Guid? CategoryId { get; init; }

    public bool? IsActive { get; init; }
}

/// <summary>
/// A product or service of the laboratory (<c>GET /api/products</c> and <c>/api/products/{id}</c>).
/// <see cref="Prices"/> is present only for callers with <c>Prices.View</c>; without it the property
/// is omitted entirely. <see cref="Version"/> is the optimistic-concurrency token of the product and
/// its standard prices.
/// </summary>
public sealed record ProductResponse(
    Guid Id,
    string Code,
    string Name,
    string Unit,
    CategoryReference? Category,
    bool IsActive,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StandardPrices? Prices,
    uint Version);

/// <summary><c>POST /api/products</c>. New products are active and have no prices yet.</summary>
public sealed record CreateProductRequest(string Code, string Name, string Unit, Guid? CategoryId);

/// <summary><c>PUT /api/products/{id}</c>: replaces the catalog data, including <see cref="IsActive"/>. Prices have their own endpoint.</summary>
public sealed record UpdateProductRequest(string Code, string Name, string Unit, Guid? CategoryId, bool IsActive, uint Version);

/// <summary>
/// <c>PUT /api/products/{id}/prices</c> (<c>Prices.Manage</c>): replaces both standard prices. A null
/// amount removes the price in that currency. <see cref="Version"/> is the product's version.
/// </summary>
public sealed record UpdateStandardPricesRequest(decimal? All, decimal? Eur, uint Version);

// ---- Rules, limits and error codes --------------------------------------------------------------

public static class CatalogLimits
{
    public const int MaxCategoryNameLength = 100;
    public const int MaxCodeLength = 30;
    public const int MaxNameLength = 200;
    public const int MaxUnitLength = 20;
    public const int MaxSearchLength = 100;
}

/// <summary>Stable error codes of the catalog module (returned as ProblemDetails <c>code</c>).</summary>
public static class CatalogErrorCodes
{
    /// <summary>409: another product already has this code (ignoring case).</summary>
    public const string ProductCodeTaken = "product_code_taken";

    /// <summary>409: another category already has this name (ignoring case).</summary>
    public const string CategoryNameTaken = "category_name_taken";

    /// <summary>409: the category still has products and can't be deleted.</summary>
    public const string CategoryInUse = "category_in_use";

    /// <summary>409: the product is referenced by other records (orders, documents) and can't be deleted; deactivate it instead.</summary>
    public const string ProductHasHistory = "product_has_history";

    /// <summary>409: an inactive product can't be used on a new document.</summary>
    public const string ProductInactive = "product_inactive";
}

/// <summary>Normalisation shared by validation and storage.</summary>
public static partial class CatalogFormats
{
    /// <summary>The product code without surrounding spaces, upper case.</summary>
    public static string NormalizeCode(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>Letters, digits and <c>. _ -</c>, starting with a letter or digit.</summary>
    public static bool IsValidCode(string? value) => CodeShape().IsMatch(NormalizeCode(value));

    /// <summary>The name used for case-insensitive uniqueness of category names.</summary>
    public static string NormalizeName(string value) => value.Trim().ToUpperInvariant();

    internal static bool NotBlank(string? value) => value is null || value.Trim().Length > 0;

    [GeneratedRegex("^[A-Z0-9][A-Z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeShape();
}

public sealed class ProductListFilterValidator : AbstractValidator<ProductListFilter>
{
    public ProductListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(CatalogLimits.MaxSearchLength);
    }
}

public sealed class CreateProductCategoryRequestValidator : AbstractValidator<CreateProductCategoryRequest>
{
    public CreateProductCategoryRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(CatalogLimits.MaxCategoryNameLength)
            .Must(CatalogFormats.NotBlank).WithMessage(CatalogMessages.NameBlank);
    }
}

public sealed class UpdateProductCategoryRequestValidator : AbstractValidator<UpdateProductCategoryRequest>
{
    public UpdateProductCategoryRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(CatalogLimits.MaxCategoryNameLength)
            .Must(CatalogFormats.NotBlank).WithMessage(CatalogMessages.NameBlank);
    }
}

public sealed class CreateProductRequestValidator : AbstractValidator<CreateProductRequest>
{
    public CreateProductRequestValidator()
    {
        RuleFor(request => request.Code).NotEmpty().MaximumLength(CatalogLimits.MaxCodeLength)
            .Must(CatalogFormats.IsValidCode).WithMessage(CatalogMessages.Code);
        RuleFor(request => request.Name).NotEmpty().MaximumLength(CatalogLimits.MaxNameLength)
            .Must(CatalogFormats.NotBlank).WithMessage(CatalogMessages.NameBlank);
        RuleFor(request => request.Unit).NotEmpty().MaximumLength(CatalogLimits.MaxUnitLength)
            .Must(CatalogFormats.NotBlank).WithMessage(CatalogMessages.UnitBlank);
    }
}

public sealed class UpdateProductRequestValidator : AbstractValidator<UpdateProductRequest>
{
    public UpdateProductRequestValidator()
    {
        RuleFor(request => request.Code).NotEmpty().MaximumLength(CatalogLimits.MaxCodeLength)
            .Must(CatalogFormats.IsValidCode).WithMessage(CatalogMessages.Code);
        RuleFor(request => request.Name).NotEmpty().MaximumLength(CatalogLimits.MaxNameLength)
            .Must(CatalogFormats.NotBlank).WithMessage(CatalogMessages.NameBlank);
        RuleFor(request => request.Unit).NotEmpty().MaximumLength(CatalogLimits.MaxUnitLength)
            .Must(CatalogFormats.NotBlank).WithMessage(CatalogMessages.UnitBlank);
    }
}

public sealed class UpdateStandardPricesRequestValidator : AbstractValidator<UpdateStandardPricesRequest>
{
    public UpdateStandardPricesRequestValidator()
    {
        RuleFor(request => request.All).Must(amount => Currencies.IsValidAmount(Currencies.All, amount!.Value)).When(request => request.All is not null)
            .WithMessage("The ALL price must be a whole, non-negative amount.");
        RuleFor(request => request.Eur).Must(amount => Currencies.IsValidAmount(Currencies.Eur, amount!.Value)).When(request => request.Eur is not null)
            .WithMessage("The EUR price must be a non-negative amount with at most 2 decimals.");
    }
}

internal static class CatalogMessages
{
    public const string NameBlank = "The name must not be blank.";
    public const string UnitBlank = "The unit must not be blank.";
    public const string Code = "The code may contain only letters, digits, '.', '_' and '-', and must start with a letter or digit.";
}
