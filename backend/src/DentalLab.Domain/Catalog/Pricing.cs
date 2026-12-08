using DentalLab.Domain.Common;

namespace DentalLab.Domain.Catalog;

/// <summary>Where a document line's final unit price came from (T13, ADR 0004).</summary>
public static class PriceSources
{
    /// <summary>The product's standard price in the document currency.</summary>
    public const string Standard = "Standard";

    /// <summary>The customer's own price for the product in the document currency.</summary>
    public const string Customer = "Customer";

    /// <summary>An authorized manual price (<c>Prices.Override</c>) entered on the document.</summary>
    public const string Manual = "Manual";
}

/// <summary>
/// The configured prices of one product for one customer in one currency (T13): the customer price
/// wins, then the standard price. Nothing is ever converted from the other currency, and a missing
/// price is never zero (an explicit zero is a real price).
/// </summary>
public sealed record ResolvedPrice(Guid ProductId, string Currency, decimal? StandardPrice, decimal? CustomerPrice)
{
    /// <summary>The suggested unit price, or null when neither price exists in <see cref="Currency"/>.</summary>
    public decimal? SuggestedPrice => CustomerPrice ?? StandardPrice;

    /// <summary><see cref="PriceSources.Customer"/>, <see cref="PriceSources.Standard"/>, or null when missing.</summary>
    public string? Source => CustomerPrice is not null ? PriceSources.Customer : StandardPrice is not null ? PriceSources.Standard : null;

    public bool IsMissing => SuggestedPrice is null;
}

/// <summary>
/// The price data a document line stores (D007, D010, ADR 0004): the standard and suggested prices at
/// the time, the final unit price and its source. Later catalog or customer price changes never touch it.
/// Quantities, line totals and rounding are the document's concern, not part of the snapshot.
/// </summary>
public sealed record PriceSnapshot(string Currency, decimal? StandardPrice, decimal? SuggestedPrice, decimal FinalPrice, string Source)
{
    /// <summary>
    /// The snapshot for a line: the manual price when one is given (the caller has already checked
    /// <c>Prices.Override</c> and the amount), otherwise the suggested price; null when the price is missing
    /// and no manual price was given.
    /// </summary>
    public static PriceSnapshot? For(ResolvedPrice price, decimal? manualPrice)
    {
        ArgumentNullException.ThrowIfNull(price);

        if (manualPrice is { } manual)
        {
            if (!Currencies.IsValidAmount(price.Currency, manual))
            {
                throw new ArgumentOutOfRangeException(nameof(manualPrice), "The manual price doesn't follow the currency scale.");
            }

            return new PriceSnapshot(price.Currency, price.StandardPrice, price.SuggestedPrice, manual, PriceSources.Manual);
        }

        return price.SuggestedPrice is { } suggested
            ? new PriceSnapshot(price.Currency, price.StandardPrice, suggested, suggested, price.Source!)
            : null;
    }
}
