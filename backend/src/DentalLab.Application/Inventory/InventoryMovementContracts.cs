using DentalLab.Domain.Inventory;
using FluentValidation;

namespace DentalLab.Application.Inventory;

// ---- Movements ----------------------------------------------------------------------------------

/// <summary>
/// <c>POST /api/inventory/movements</c> (with an <c>Idempotency-Key</c> header). <see cref="Quantity"/> is
/// positive for <c>StockIn</c> and <c>StockOut</c> and signed (non-zero) for an <c>Adjustment</c>; it may have
/// no more decimals than the material's unit allows. <see cref="BatchId"/> is required exactly for materials
/// that track batches. <see cref="OrderId"/> only for a <c>StockOut</c>. <see cref="Reason"/> is required for
/// an <c>Adjustment</c>. <see cref="MovementDate"/> is a business date (default today, never in the future).
/// </summary>
public sealed record RecordMovementRequest(
    string Type,
    Guid MaterialId,
    Guid? BatchId,
    decimal Quantity,
    DateOnly? MovementDate,
    Guid? OrderId,
    string? Reason);

/// <summary>Filters for <c>GET /api/inventory/movements</c> (bound from the query string next to the paging parameters).</summary>
public sealed record MovementListFilter
{
    public Guid? MaterialId { get; init; }

    public Guid? BatchId { get; init; }

    public string? Type { get; init; }

    public Guid? OrderId { get; init; }

    /// <summary>Inclusive lower bound of the movement date.</summary>
    public DateOnly? DateFrom { get; init; }

    /// <summary>Inclusive upper bound of the movement date.</summary>
    public DateOnly? DateTo { get; init; }
}

/// <summary>A material as referenced by a movement or a stock line.</summary>
public sealed record MovementMaterialReference(Guid Id, string Code, string Name, string Unit);

/// <summary>A batch as referenced by a movement.</summary>
public sealed record MovementBatchReference(Guid Id, string LotNumber, DateOnly? ExpiryDate);

/// <summary>An order as referenced by a stock-out movement (number only; no patient data).</summary>
public sealed record MovementOrderReference(Guid Id, string Number);

/// <summary>
/// An immutable ledger entry (<c>GET /api/inventory/movements[/{id}]</c>). <see cref="Quantity"/> is signed
/// (negative for stock leaving), at the material's unit scale. Movements carry no cost or value.
/// </summary>
public sealed record MovementResponse(
    Guid Id,
    string Type,
    MovementMaterialReference Material,
    MovementBatchReference? Batch,
    decimal Quantity,
    DateOnly MovementDate,
    MovementOrderReference? Order,
    string? Reason,
    DateTime CreatedAt,
    Guid CreatedByUserId);

// ---- Stock --------------------------------------------------------------------------------------

/// <summary>Filters for <c>GET /api/inventory/stock</c>.</summary>
public sealed record StockListFilter
{
    /// <summary>Case-insensitive "contains" match on the material code or name.</summary>
    public string? Search { get; init; }

    public Guid? CategoryId { get; init; }

    public bool? IsActive { get; init; }

    /// <summary>Only materials whose stock is below their minimum (true) or not (false).</summary>
    public bool? BelowMinimum { get; init; }
}

/// <summary>
/// The stock of a material, derived from its ledger (<c>GET /api/inventory/stock</c>): never stored, never
/// negative. <see cref="BelowMinimum"/> compares it with the material's optional minimum. No cost or value.
/// </summary>
public sealed record StockResponse(
    MovementMaterialReference Material,
    int QuantityDecimals,
    bool TracksBatches,
    bool IsActive,
    decimal Quantity,
    decimal? MinimumQuantity,
    bool BelowMinimum);

/// <summary>The stock of one batch, derived from its ledger.</summary>
public sealed record BatchStockResponse(Guid BatchId, string LotNumber, DateOnly? ExpiryDate, bool IsActive, decimal Quantity);

/// <summary><c>GET /api/inventory/stock/{materialId}</c>: the material's stock and, for batch-tracked materials, every batch's stock.</summary>
public sealed record MaterialStockResponse(StockResponse Stock, IReadOnlyList<BatchStockResponse> Batches);

// ---- Rules --------------------------------------------------------------------------------------

public static class InventoryMovementLimits
{
    public const int MaxReasonLength = 500;

    /// <summary>The earliest accepted movement date.</summary>
    public static readonly DateOnly EarliestMovementDate = new(2000, 1, 1);
}

/// <summary>Stable error codes of inventory movements (returned as ProblemDetails <c>code</c>).</summary>
public static class InventoryMovementErrorCodes
{
    /// <summary>409: the movement would make the material's stock negative.</summary>
    public const string InsufficientStock = "insufficient_stock";

    /// <summary>409: the movement would make the batch's stock negative.</summary>
    public const string InsufficientBatchStock = "insufficient_batch_stock";

    /// <summary>409: an inactive material accepts only stock-reducing movements.</summary>
    public const string MaterialInactive = "material_inactive";

    /// <summary>409: an inactive batch accepts only stock-reducing movements.</summary>
    public const string BatchInactive = "batch_inactive";

    /// <summary>409: a stock-out can't reference a cancelled order.</summary>
    public const string OrderCancelled = "movement_order_cancelled";

    /// <summary>409: the <c>Idempotency-Key</c> was already used for a different request (or by another user).</summary>
    public const string IdempotencyKeyReused = "idempotency_key_reused";

    /// <summary>409: batch tracking or the unit can't change once the material has movements.</summary>
    public const string MaterialHasMovements = "material_has_movements";

    /// <summary>409: the unit's decimals can't be reduced below the precision of the material's recorded movements.</summary>
    public const string QuantityDecimalsIncompatible = "material_quantity_decimals_incompatible";
}

public sealed class RecordMovementRequestValidator : AbstractValidator<RecordMovementRequest>
{
    public RecordMovementRequestValidator()
    {
        RuleFor(request => request.Type).Must(InventoryMovementTypes.IsKnown).WithMessage("The type must be StockIn, StockOut or Adjustment.");
        RuleFor(request => request.MaterialId).NotEmpty();
        RuleFor(request => request.BatchId).Must(id => id != Guid.Empty).When(request => request.BatchId is not null).WithMessage("The batch id is invalid.");
        RuleFor(request => request.Quantity)
            .Must((request, quantity) => StockRules.IsValidEnteredQuantity(request.Type, quantity))
            .When(request => InventoryMovementTypes.IsKnown(request.Type))
            .WithMessage("StockIn and StockOut need a positive quantity, an Adjustment a non-zero one, within the supported range.");
        RuleFor(request => request.Quantity)
            .Must(quantity => MaterialQuantities.IsValid(Math.Abs(quantity), MaterialQuantities.MaxDecimals))
            .WithMessage("A quantity has at most 3 decimals.");
        RuleFor(request => request.OrderId).Null().When(request => request.Type != InventoryMovementTypes.StockOut)
            .WithMessage("Only a StockOut may reference an order.");
        RuleFor(request => request.OrderId).Must(id => id != Guid.Empty).When(request => request.OrderId is not null).WithMessage("The order id is invalid.");
        RuleFor(request => request.Reason).MaximumLength(InventoryMovementLimits.MaxReasonLength)
            .Must(reason => reason is null || reason.Trim().Length > 0).WithMessage("The reason must not be blank.");
        RuleFor(request => request.Reason).NotEmpty().When(request => request.Type == InventoryMovementTypes.Adjustment)
            .WithMessage("An adjustment needs a reason.");
        RuleFor(request => request.MovementDate).GreaterThanOrEqualTo(InventoryMovementLimits.EarliestMovementDate)
            .When(request => request.MovementDate is not null);
    }
}

public sealed class MovementListFilterValidator : AbstractValidator<MovementListFilter>
{
    public MovementListFilterValidator()
    {
        RuleFor(filter => filter.Type).Must(InventoryMovementTypes.IsKnown).When(filter => filter.Type is not null)
            .WithMessage("The type must be StockIn, StockOut or Adjustment.");
        RuleFor(filter => filter.DateTo).GreaterThanOrEqualTo(filter => filter.DateFrom)
            .When(filter => filter.DateFrom is not null && filter.DateTo is not null)
            .WithMessage("The end of the date range can't be before its start.");
    }
}

public sealed class StockListFilterValidator : AbstractValidator<StockListFilter>
{
    public StockListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(InventoryLimits.MaxSearchLength);
    }
}
