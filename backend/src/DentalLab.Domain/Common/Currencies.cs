namespace DentalLab.Domain.Common;

/// <summary>
/// The supported currencies (D007): Albanian lek and euro. There is no conversion between them and
/// amounts are never totalled across currencies. Codes are ISO 4217, upper case.
/// </summary>
public static class Currencies
{
    public const string All = "ALL";
    public const string Eur = "EUR";

    /// <summary>
    /// Largest amount a <c>numeric(18,2)</c> column holds (16 integer digits, 2 decimals).
    /// </summary>
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;

    /// <summary>Every supported code.</summary>
    public static IReadOnlyList<string> Supported { get; } = [All, Eur];

    /// <summary>True only for an exact supported code (case-sensitive: <c>"eur"</c> is not accepted).</summary>
    public static bool IsSupported(string? code) => code is All or Eur;

    /// <summary>Decimal places of the currency (D007): ALL 0, EUR 2.</summary>
    /// <exception cref="ArgumentException">For an unsupported code.</exception>
    public static int Scale(string code) => code switch
    {
        All => 0,
        Eur => 2,
        _ => throw new ArgumentException($"Unsupported currency '{code}'.", nameof(code)),
    };

    /// <summary>
    /// A money amount that is valid in the currency: not negative, within <see cref="MaxAmount"/> and
    /// with no more decimals than the currency's scale (an ALL amount is a whole number). Zero is valid.
    /// </summary>
    public static bool IsValidAmount(string? code, decimal amount) =>
        IsSupported(code)
        && amount >= 0
        && amount <= MaxAmount
        && decimal.Round(amount, Scale(code!), MidpointRounding.AwayFromZero) == amount;

    /// <summary>
    /// A stored amount written at the currency's scale (a <c>numeric(18,2)</c> ALL value 15000.00 becomes
    /// 15000). Only for presenting valid amounts; input amounts are validated, never rounded.
    /// </summary>
    public static decimal AtScale(string code, decimal amount) => decimal.Round(amount, Scale(code), MidpointRounding.AwayFromZero);
}
