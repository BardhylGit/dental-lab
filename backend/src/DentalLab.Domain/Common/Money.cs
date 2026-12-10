namespace DentalLab.Domain.Common;

/// <summary>
/// The one rounding rule for document amounts (D007, ADR 0004), shared by orders, quotations and
/// invoices: <c>LineTotal = Round(Quantity × UnitPrice, scale, AwayFromZero)</c> and
/// <c>Total = Σ LineTotal</c> (the sum itself is never rounded again). Amounts never mix currencies.
/// </summary>
public static class Money
{
    /// <summary>The rounded total of one line in the currency's scale (ALL 0, EUR 2 decimals).</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// For a quantity that isn't positive or a unit price that isn't a valid amount in the currency.
    /// </exception>
    public static decimal LineTotal(string currency, int quantity, decimal unitPrice)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (!Currencies.IsValidAmount(currency, unitPrice))
        {
            throw new ArgumentOutOfRangeException(nameof(unitPrice), "The unit price isn't a valid amount in the currency.");
        }

        // quantity ≤ int.MaxValue and unitPrice ≤ Currencies.MaxAmount: the product (< 2.2e25) fits in decimal.
        return decimal.Round(quantity * unitPrice, Currencies.Scale(currency), MidpointRounding.AwayFromZero);
    }

    /// <summary>The document total: the sum of the already rounded line totals.</summary>
    public static decimal Total(IEnumerable<decimal> lineTotals)
    {
        ArgumentNullException.ThrowIfNull(lineTotals);
        return lineTotals.Aggregate(0m, (sum, line) => sum + line);
    }

    /// <summary>Whether an amount fits a <c>numeric(18,2)</c> money column (0 to <see cref="Currencies.MaxAmount"/>).</summary>
    public static bool IsStorable(decimal amount) => amount is >= 0 and <= Currencies.MaxAmount;
}
