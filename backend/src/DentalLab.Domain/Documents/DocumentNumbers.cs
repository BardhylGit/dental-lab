using System.Globalization;

namespace DentalLab.Domain.Documents;

/// <summary>
/// Numbered document types (D014, ADR 0004). Each type has its own sequence per Europe/Tirane business
/// year; the code is also the number prefix.
/// </summary>
public static class DocumentTypes
{
    public const string Order = "ORD";
    public const string Quotation = "QUO";
    public const string Invoice = "INV";

    public static IReadOnlyList<string> All { get; } = [Order, Quotation, Invoice];

    public static bool IsDefined(string? type) => type is Order or Quotation or Invoice;
}

/// <summary>Document number format <c>PREFIX-YYYY-NNNNN</c> (for example <c>ORD-2026-00042</c>).</summary>
public static class DocumentNumbers
{
    /// <summary>
    /// Formats a number. The sequence part has at least five digits; a year with more than 99 999
    /// documents of one type simply continues with six digits (the number stays unique).
    /// </summary>
    /// <exception cref="ArgumentException">For an unknown type.</exception>
    /// <exception cref="ArgumentOutOfRangeException">For a year outside 2000–9999 or a sequence that isn't positive.</exception>
    public static string Format(string type, int year, long sequence)
    {
        if (!DocumentTypes.IsDefined(type))
        {
            throw new ArgumentException($"Unknown document type '{type}'.", nameof(type));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(year, 2000);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, 9999);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sequence);

        return string.Create(CultureInfo.InvariantCulture, $"{type}-{year:D4}-{sequence:D5}");
    }
}
