using System.Text.Json.Serialization;
using DentalLab.Domain.Common;
using FluentValidation;

namespace DentalLab.Application.Catalog;

/// <summary>
/// The amounts of a customer price: the customer's own price and, for comparison, the product's
/// standard price in the same currency (null when the product has none in that currency).
/// </summary>
public sealed record CustomerPriceAmounts(decimal Amount, decimal? StandardAmount);

/// <summary>
/// A customer's own price for a product in one currency (T13, <c>/api/customers/{customerId}/prices</c>).
/// <see cref="Prices"/> is present only for callers with <c>Prices.View</c>; without it the property is
/// omitted entirely. <see cref="Version"/> is the optimistic-concurrency token.
/// </summary>
public sealed record CustomerPriceResponse(
    Guid Id,
    Guid CustomerId,
    Guid ProductId,
    string ProductCode,
    string ProductName,
    bool ProductIsActive,
    string Currency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CustomerPriceAmounts? Prices,
    uint Version);

/// <summary>Filters for <c>GET /api/customers/{customerId}/prices</c>.</summary>
public sealed record CustomerPriceListFilter
{
    /// <summary>Case-insensitive "contains" match on the product code or name.</summary>
    public string? Search { get; init; }

    public string? Currency { get; init; }
}

/// <summary><c>POST /api/customers/{customerId}/prices</c>: 409 <c>customer_price_exists</c> when the customer already has a price for the product in the currency.</summary>
public sealed record CreateCustomerPriceRequest(Guid ProductId, string Currency, decimal Amount);

/// <summary><c>PUT /api/customers/{customerId}/prices/{id}</c>: a new amount in the price's own currency.</summary>
public sealed record UpdateCustomerPriceRequest(decimal Amount, uint Version);

/// <summary>Stable error codes of customer prices and price resolution (returned as ProblemDetails <c>code</c>).</summary>
public static class PricingErrorCodes
{
    /// <summary>409: the customer already has a price for this product and currency; change that one instead.</summary>
    public const string CustomerPriceExists = "customer_price_exists";

    /// <summary>409: neither a customer price nor a standard price exists in the document currency (never zero, never another currency).</summary>
    public const string PriceMissing = "price_missing";

    /// <summary>403: a manual unit price needs <c>Prices.Override</c>.</summary>
    public const string PriceOverrideForbidden = "price_override_forbidden";
}

public sealed class CustomerPriceListFilterValidator : AbstractValidator<CustomerPriceListFilter>
{
    public CustomerPriceListFilterValidator()
    {
        RuleFor(filter => filter.Search).MaximumLength(CatalogLimits.MaxSearchLength);
        RuleFor(filter => filter.Currency).Must(Currencies.IsSupported).When(filter => filter.Currency is not null)
            .WithMessage(PricingMessages.Currency);
    }
}

public sealed class CreateCustomerPriceRequestValidator : AbstractValidator<CreateCustomerPriceRequest>
{
    public CreateCustomerPriceRequestValidator()
    {
        RuleFor(request => request.ProductId).NotEmpty();
        RuleFor(request => request.Currency).NotEmpty().Must(Currencies.IsSupported).WithMessage(PricingMessages.Currency);
        RuleFor(request => request.Amount).Must((request, amount) => Currencies.IsValidAmount(request.Currency, amount))
            .When(request => Currencies.IsSupported(request.Currency))
            .WithMessage(PricingMessages.Amount);
    }
}

public sealed class UpdateCustomerPriceRequestValidator : AbstractValidator<UpdateCustomerPriceRequest>
{
    public UpdateCustomerPriceRequestValidator()
    {
        // The currency scale is checked by the service against the price's own currency.
        RuleFor(request => request.Amount).InclusiveBetween(0m, Currencies.MaxAmount).WithMessage(PricingMessages.Amount);
    }
}

public static class PricingMessages
{
    public const string Currency = "The currency must be ALL or EUR.";
    public const string Amount = "The amount must be non-negative with no more decimals than the currency allows (ALL 0, EUR 2).";
}
