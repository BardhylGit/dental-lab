namespace DentalLab.Domain.Inventory;

/// <summary>The kinds of inventory movement (D017). Stored as text; existing values never change meaning.</summary>
public static class InventoryMovementTypes
{
    /// <summary>Material received: a positive quantity.</summary>
    public const string StockIn = "StockIn";

    /// <summary>Material used or removed: a positive quantity entered, stored negative. May reference an order.</summary>
    public const string StockOut = "StockOut";

    /// <summary>A correction (count difference, damage, error): a signed, non-zero quantity with a mandatory reason.</summary>
    public const string Adjustment = "Adjustment";

    public static IReadOnlyList<string> All { get; } = [StockIn, StockOut, Adjustment];

    public static bool IsKnown(string? type) => type is StockIn or StockOut or Adjustment;
}

/// <summary>
/// Rules of the immutable inventory ledger (D017). Stock is never stored: the balance of a material (or of
/// one of its batches) is the sum of its signed movement quantities. Negative stock is never allowed,
/// neither for the material nor for a batch. Corrections are new movements.
/// </summary>
public static class StockRules
{
    /// <summary>
    /// Whether <paramref name="quantity"/> as entered is valid for the movement type: StockIn and StockOut
    /// take a positive quantity, an Adjustment a signed, non-zero one. The magnitude is limited by
    /// <see cref="MaterialQuantities.MaxQuantity"/>; the material's own decimals are checked separately.
    /// </summary>
    public static bool IsValidEnteredQuantity(string type, decimal quantity) =>
        Math.Abs(quantity) <= MaterialQuantities.MaxQuantity
        && type switch
        {
            InventoryMovementTypes.StockIn or InventoryMovementTypes.StockOut => quantity > 0,
            InventoryMovementTypes.Adjustment => quantity != 0,
            _ => false,
        };

    /// <summary>The signed quantity stored in the ledger: StockOut is negative, the others as entered.</summary>
    public static decimal LedgerQuantity(string type, decimal quantity) =>
        type == InventoryMovementTypes.StockOut ? -quantity : quantity;

    /// <summary>Whether a movement may be recorded on an inactive material or batch: only stock-reducing ones (using up or writing off what is left).</summary>
    public static bool AllowedWhenInactive(decimal signedQuantity) => signedQuantity < 0;

    /// <summary>Whether a balance after a movement is allowed (never negative).</summary>
    public static bool IsAllowedBalance(decimal balance) => balance >= 0;

    /// <summary>Whether a stock balance is below the material's minimum (null: no minimum). Equal to the minimum is not below.</summary>
    public static bool IsBelowMinimum(decimal balance, decimal? minimum) => minimum is { } value && balance < value;
}
