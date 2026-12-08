namespace DentalLab.Domain.Common;

/// <summary>
/// The supported currencies (D007): Albanian lek and euro. There is no conversion between them and
/// amounts are never totalled across currencies. Codes are ISO 4217, upper case.
/// </summary>
public static class Currencies
{
    public const string All = "ALL";
    public const string Eur = "EUR";

    /// <summary>Every supported code.</summary>
    public static IReadOnlyList<string> Supported { get; } = [All, Eur];

    /// <summary>True only for an exact supported code (case-sensitive: <c>"eur"</c> is not accepted).</summary>
    public static bool IsSupported(string? code) => code is All or Eur;
}
