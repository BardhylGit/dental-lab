using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DentalLab.Domain.Common;
using DentalLab.Domain.Inventory;
using FluentValidation;

namespace DentalLab.Application.Inventory;

// ---- Material categories ------------------------------------------------------------------------

/// <summary>A material category (<c>GET /api/material-categories</c>). <see cref="Version"/> is the optimistic-concurrency token.</summary>
public sealed record MaterialCategoryResponse(Guid Id, string Name, int MaterialCount, uint Version);

/// <summary><c>POST /api/material-categories</c>.</summary>
public sealed record CreateMaterialCategoryRequest(string Name);

/// <summary><c>PUT /api/material-categories/{id}</c>.</summary>
public sealed record UpdateMaterialCategoryRequest(string Name, uint Version);

// ---- Suppliers ----------------------------------------------------------------------------------

/// <summary>Filters for <c>GET /api/suppliers</c> (bound from the query string next to the paging parameters).</summary>
public sealed record SupplierListFilter
{
    /// <summary>Case-insensitive "contains" match on the name, phone or email.</summary>
    public string? Search { get; init; }

    public bool? IsActive { get; init; }
}

/// <summary>A supplier of materials (<c>GET /api/suppliers</c>). Names are unique ignoring case.</summary>
public sealed record SupplierResponse(Guid Id, string Name, string? Phone, string? Email, string? Address, bool IsActive, uint Version);

/// <summary><c>POST /api/suppliers</c>. New suppliers are active.</summary>
public sealed record CreateSupplierRequest(string Name, string? Phone, string? Email, string? Address);

/// <summary><c>PUT /api/suppliers/{id}</c>: replaces the supplier's data, including <see cref="IsActive"/>.</summary>
public sealed record UpdateSupplierRequest(string Name, string? Phone, string? Email, string? Address, bool IsActive, uint Version);

// ---- Materials ----------------------------------------------------------------------------------

/// <summary>A supplier as referenced by a material.</summary>
public sealed record SupplierReference(Guid Id, string Name);

/// <summary>A material category as referenced by a material.</summary>
public sealed record MaterialCategoryReference(Guid Id, string Name);

/// <summary>
/// The optional, informational cost of a material (D017) in one currency, never converted. Both values
/// are null when no cost is recorded (missing, never zero). Shown only with <c>Materials.ViewCost</c>.
/// </summary>
public sealed record MaterialCost(decimal? Amount, string? Currency);

/// <summary>Filters for <c>GET /api/materials</c> (bound from the query string next to the paging parameters).</summary>
public sealed record MaterialListFilter
{
    /// <summary>Case-insensitive "contains" match on the code or name.</summary>
    public string? Search { get; init; }

    public Guid? CategoryId { get; init; }

    public Guid? SupplierId { get; init; }

    public bool? IsActive { get; init; }
}

/// <summary>
/// A material used by the laboratory (<c>GET /api/materials</c> and <c>/api/materials/{id}</c>).
/// <see cref="QuantityDecimals"/> is how many decimals the unit allows (0–3); <see cref="MinimumQuantity"/>
/// (null: no minimum) follows it. <see cref="Cost"/> is present only for callers with
/// <c>Materials.ViewCost</c>; without it the property is omitted entirely. There is no stock here: stock
/// comes from the inventory ledger (T29). <see cref="Version"/> guards the material and its cost.
/// </summary>
public sealed record MaterialResponse(
    Guid Id,
    string Code,
    string Name,
    string Unit,
    int QuantityDecimals,
    decimal? MinimumQuantity,
    MaterialCategoryReference? Category,
    SupplierReference? Supplier,
    bool TracksBatches,
    bool IsActive,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MaterialCost? Cost,
    uint Version);

/// <summary>The material data validated the same way on creation and update.</summary>
public interface IMaterialFields
{
    string Code { get; }

    string Name { get; }

    string Unit { get; }

    int QuantityDecimals { get; }

    decimal? MinimumQuantity { get; }
}

/// <summary><c>POST /api/materials</c>. New materials are active and have no cost yet (the cost has its own endpoint).</summary>
public sealed record CreateMaterialRequest(
    string Code,
    string Name,
    string Unit,
    int QuantityDecimals,
    decimal? MinimumQuantity,
    Guid? CategoryId,
    Guid? SupplierId,
    bool TracksBatches) : IMaterialFields;

/// <summary><c>PUT /api/materials/{id}</c>: replaces the material data, including <see cref="IsActive"/>. The cost is not touched.</summary>
public sealed record UpdateMaterialRequest(
    string Code,
    string Name,
    string Unit,
    int QuantityDecimals,
    decimal? MinimumQuantity,
    Guid? CategoryId,
    Guid? SupplierId,
    bool TracksBatches,
    bool IsActive,
    uint Version) : IMaterialFields;

/// <summary>
/// <c>PUT /api/materials/{id}/cost</c> (<c>Materials.Manage</c> and <c>Materials.ViewCost</c>): sets the
/// cost, or removes it when both values are null. <see cref="Version"/> is the material's version.
/// </summary>
public sealed record UpdateMaterialCostRequest(decimal? Amount, string? Currency, uint Version);

// ---- Batches ------------------------------------------------------------------------------------

/// <summary>Filters for <c>GET /api/materials/{materialId}/batches</c>.</summary>
public sealed record MaterialBatchListFilter
{
    public bool? IsActive { get; init; }
}

/// <summary>
/// A batch (lot) of a batch-tracked material (D017), with an optional expiry date (a business date).
/// Lot numbers are unique per material ignoring case.
/// </summary>
public sealed record MaterialBatchResponse(Guid Id, Guid MaterialId, string LotNumber, DateOnly? ExpiryDate, bool IsActive, uint Version);

/// <summary><c>POST /api/materials/{materialId}/batches</c>. Only for a material that tracks batches. New batches are active.</summary>
public sealed record CreateMaterialBatchRequest(string LotNumber, DateOnly? ExpiryDate);

/// <summary><c>PUT /api/materials/{materialId}/batches/{id}</c>.</summary>
public sealed record UpdateMaterialBatchRequest(string LotNumber, DateOnly? ExpiryDate, bool IsActive, uint Version);

// ---- Rules, limits and error codes --------------------------------------------------------------

public static class InventoryLimits
{
    public const int MaxCategoryNameLength = 100;
    public const int MaxCodeLength = 30;
    public const int MaxNameLength = 200;
    public const int MaxUnitLength = 20;
    public const int MaxSupplierNameLength = 200;
    public const int MaxPhoneLength = 50;
    public const int MaxEmailLength = 256;
    public const int MaxAddressLength = 500;
    public const int MaxLotNumberLength = 50;
    public const int MaxSearchLength = 100;
}

/// <summary>Stable error codes of the materials module (returned as ProblemDetails <c>code</c>).</summary>
public static class InventoryErrorCodes
{
    /// <summary>409: another material already has this code (ignoring case).</summary>
    public const string MaterialCodeTaken = "material_code_taken";

    /// <summary>409: another material category already has this name (ignoring case).</summary>
    public const string MaterialCategoryNameTaken = "material_category_name_taken";

    /// <summary>409: the material category still has materials and can't be deleted.</summary>
    public const string MaterialCategoryInUse = "material_category_in_use";

    /// <summary>409: another supplier already has this name (ignoring case).</summary>
    public const string SupplierNameTaken = "supplier_name_taken";

    /// <summary>409: the supplier is referenced by materials (or later records) and can't be deleted; deactivate it instead.</summary>
    public const string SupplierHasHistory = "supplier_has_history";

    /// <summary>409: an inactive supplier can't be newly assigned to a material.</summary>
    public const string SupplierInactive = "supplier_inactive";

    /// <summary>409: the material is referenced by batches (or later by inventory movements) and can't be deleted; deactivate it instead.</summary>
    public const string MaterialHasHistory = "material_has_history";

    /// <summary>409: batch tracking can't be turned off while the material has batches.</summary>
    public const string MaterialHasBatches = "material_has_batches";

    /// <summary>409: batches exist only for a material that tracks batches.</summary>
    public const string MaterialNotBatchTracked = "material_not_batch_tracked";

    /// <summary>409: the material already has a batch with this lot number (ignoring case).</summary>
    public const string BatchLotTaken = "batch_lot_taken";

    /// <summary>409: the batch is referenced by later records (inventory movements) and can't be deleted; deactivate it instead.</summary>
    public const string BatchHasHistory = "batch_has_history";
}

/// <summary>Normalisation shared by validation and storage.</summary>
public static partial class InventoryFormats
{
    /// <summary>The material code without surrounding spaces, upper case.</summary>
    public static string NormalizeCode(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>Letters, digits and <c>. _ -</c>, starting with a letter or digit (the same shape as product codes).</summary>
    public static bool IsValidCode(string? value) => CodeShape().IsMatch(NormalizeCode(value));

    /// <summary>The value used for case-insensitive uniqueness of names and lot numbers.</summary>
    public static string NormalizeName(string value) => value.Trim().ToUpperInvariant();

    /// <summary>An optional text without surrounding spaces; null when blank.</summary>
    public static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static bool NotBlank(string? value) => value is null || value.Trim().Length > 0;

    [GeneratedRegex("^[A-Z0-9][A-Z0-9._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeShape();
}

public sealed class MaterialListFilterValidator : AbstractValidator<MaterialListFilter>
{
    public MaterialListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(InventoryLimits.MaxSearchLength);
    }
}

public sealed class SupplierListFilterValidator : AbstractValidator<SupplierListFilter>
{
    public SupplierListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(InventoryLimits.MaxSearchLength);
    }
}

public sealed class CreateMaterialCategoryRequestValidator : AbstractValidator<CreateMaterialCategoryRequest>
{
    public CreateMaterialCategoryRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(InventoryLimits.MaxCategoryNameLength)
            .Must(InventoryFormats.NotBlank).WithMessage(InventoryMessages.NameBlank);
    }
}

public sealed class UpdateMaterialCategoryRequestValidator : AbstractValidator<UpdateMaterialCategoryRequest>
{
    public UpdateMaterialCategoryRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(InventoryLimits.MaxCategoryNameLength)
            .Must(InventoryFormats.NotBlank).WithMessage(InventoryMessages.NameBlank);
    }
}

public sealed class CreateSupplierRequestValidator : AbstractValidator<CreateSupplierRequest>
{
    public CreateSupplierRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(InventoryLimits.MaxSupplierNameLength)
            .Must(InventoryFormats.NotBlank).WithMessage(InventoryMessages.NameBlank);
        RuleFor(request => request.Phone).MaximumLength(InventoryLimits.MaxPhoneLength);
        RuleFor(request => request.Email).MaximumLength(InventoryLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrWhiteSpace(request.Email));
        RuleFor(request => request.Address).MaximumLength(InventoryLimits.MaxAddressLength);
    }
}

public sealed class UpdateSupplierRequestValidator : AbstractValidator<UpdateSupplierRequest>
{
    public UpdateSupplierRequestValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(InventoryLimits.MaxSupplierNameLength)
            .Must(InventoryFormats.NotBlank).WithMessage(InventoryMessages.NameBlank);
        RuleFor(request => request.Phone).MaximumLength(InventoryLimits.MaxPhoneLength);
        RuleFor(request => request.Email).MaximumLength(InventoryLimits.MaxEmailLength).EmailAddress().When(request => !string.IsNullOrWhiteSpace(request.Email));
        RuleFor(request => request.Address).MaximumLength(InventoryLimits.MaxAddressLength);
    }
}

/// <summary>Validation shared by material creation and update.</summary>
public abstract class MaterialFieldsValidator<T> : AbstractValidator<T>
    where T : IMaterialFields
{
    protected MaterialFieldsValidator()
    {
        RuleFor(request => request.Code).NotEmpty().MaximumLength(InventoryLimits.MaxCodeLength)
            .Must(InventoryFormats.IsValidCode).WithMessage(InventoryMessages.Code);
        RuleFor(request => request.Name).NotEmpty().MaximumLength(InventoryLimits.MaxNameLength)
            .Must(InventoryFormats.NotBlank).WithMessage(InventoryMessages.NameBlank);
        RuleFor(request => request.Unit).NotEmpty().MaximumLength(InventoryLimits.MaxUnitLength)
            .Must(InventoryFormats.NotBlank).WithMessage(InventoryMessages.UnitBlank);
        RuleFor(request => request.QuantityDecimals).Must(MaterialQuantities.IsValidDecimals)
            .WithMessage($"The unit's decimals must be between {MaterialQuantities.MinDecimals} and {MaterialQuantities.MaxDecimals}.");
        RuleFor(request => request.MinimumQuantity)
            .Must((request, minimum) => MaterialQuantities.IsValid(minimum!.Value, request.QuantityDecimals))
            .When(request => request.MinimumQuantity is not null && MaterialQuantities.IsValidDecimals(request.QuantityDecimals))
            .WithMessage("The minimum quantity must be a non-negative quantity with no more decimals than the unit allows.");
    }
}

public sealed class CreateMaterialRequestValidator : MaterialFieldsValidator<CreateMaterialRequest>;

public sealed class UpdateMaterialRequestValidator : MaterialFieldsValidator<UpdateMaterialRequest>;

public sealed class UpdateMaterialCostRequestValidator : AbstractValidator<UpdateMaterialCostRequest>
{
    public UpdateMaterialCostRequestValidator()
    {
        RuleFor(request => request.Currency).NotNull().When(request => request.Amount is not null)
            .WithMessage("A cost needs a currency.");
        RuleFor(request => request.Currency).Null().When(request => request.Amount is null)
            .WithMessage("A currency without an amount is not a cost: send both values or neither.");
        RuleFor(request => request.Currency).Must(Currencies.IsSupported).When(request => request.Currency is not null)
            .WithMessage("The currency must be ALL or EUR.");
        RuleFor(request => request.Amount)
            .Must((request, amount) => Currencies.IsValidAmount(request.Currency, amount!.Value))
            .When(request => request.Amount is not null && Currencies.IsSupported(request.Currency))
            .WithMessage("The cost must be a non-negative amount in the currency's scale (ALL whole, EUR at most 2 decimals).");
    }
}

public sealed class CreateMaterialBatchRequestValidator : AbstractValidator<CreateMaterialBatchRequest>
{
    public CreateMaterialBatchRequestValidator()
    {
        RuleFor(request => request.LotNumber).NotEmpty().MaximumLength(InventoryLimits.MaxLotNumberLength)
            .Must(InventoryFormats.NotBlank).WithMessage(InventoryMessages.LotBlank);
    }
}

public sealed class UpdateMaterialBatchRequestValidator : AbstractValidator<UpdateMaterialBatchRequest>
{
    public UpdateMaterialBatchRequestValidator()
    {
        RuleFor(request => request.LotNumber).NotEmpty().MaximumLength(InventoryLimits.MaxLotNumberLength)
            .Must(InventoryFormats.NotBlank).WithMessage(InventoryMessages.LotBlank);
    }
}

internal static class InventoryMessages
{
    public const string NameBlank = "The name must not be blank.";
    public const string UnitBlank = "The unit must not be blank.";
    public const string LotBlank = "The lot number must not be blank.";
    public const string Code = "The code may contain only letters, digits, '.', '_' and '-', and must start with a letter or digit.";
}
