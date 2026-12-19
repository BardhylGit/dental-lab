namespace DentalLab.Domain.Inventory;

/// <summary>
/// Material quantities (D006, D017): decimal, stored as <c>numeric(18,3)</c>. Each material declares how
/// many decimals its unit allows (<see cref="MinDecimals"/> to <see cref="MaxDecimals"/>; for example 0 for
/// pieces, 3 for grams). Quantities are validated against that scale, never rounded.
/// </summary>
public static class MaterialQuantities
{
    /// <summary>The database scale of every material quantity.</summary>
    public const int MaxDecimals = 3;

    public const int MinDecimals = 0;

    /// <summary>Largest quantity a <c>numeric(18,3)</c> column holds (15 integer digits, 3 decimals).</summary>
    public const decimal MaxQuantity = 999_999_999_999_999.999m;

    /// <summary>A valid number of decimals for a material's unit.</summary>
    public static bool IsValidDecimals(int decimals) => decimals is >= MinDecimals and <= MaxDecimals;

    /// <summary>
    /// A quantity that is valid for a unit with <paramref name="decimals"/> decimals: not negative, within
    /// <see cref="MaxQuantity"/> and with no more decimals than allowed. Zero is valid (a minimum of zero).
    /// </summary>
    public static bool IsValid(decimal quantity, int decimals) =>
        IsValidDecimals(decimals)
        && quantity >= 0
        && quantity <= MaxQuantity
        && decimal.Round(quantity, decimals, MidpointRounding.AwayFromZero) == quantity;

    /// <summary>
    /// A stored quantity written at the unit's scale (a <c>numeric(18,3)</c> value 5.000 for a unit without
    /// decimals becomes 5). Only for presenting valid quantities; input quantities are validated, never rounded.
    /// </summary>
    public static decimal AtScale(decimal quantity, int decimals) => decimal.Round(quantity, decimals, MidpointRounding.AwayFromZero);
}
