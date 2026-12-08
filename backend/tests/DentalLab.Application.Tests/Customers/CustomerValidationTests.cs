using DentalLab.Application.Customers;

namespace DentalLab.Application.Tests.Customers;

public sealed class CustomerValidationTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData(" l12345678a ", "L12345678A")]
    public void BusinessIdentifiersAreTrimmedAndUpperCased(string? input, string? expected) =>
        Assert.Equal(expected, CustomerFormats.NormalizeBusinessIdentifier(input));

    [Theory]
    [InlineData(null, true)]
    [InlineData("L12345678A", true)]
    [InlineData("l12345678a", true)]
    [InlineData("L-1234", false)]
    [InlineData("L 1234", false)]
    public void BusinessIdentifiersHaveOnlyLettersAndDigits(string? value, bool valid) =>
        Assert.Equal(valid, CustomerFormats.IsValidBusinessIdentifier(value));

    [Fact]
    public void AValidCustomerPasses() =>
        Assert.True(new CreateCustomerRequestValidator().Validate(new CreateCustomerRequest("Klinika", "L12345678A", null, "info@klinika.al", null, "ALL")).IsValid);

    [Theory]
    [InlineData("eur")]
    [InlineData("USD")]
    [InlineData("")]
    public void TheDefaultCurrencyMustBeAllOrEur(string currency)
    {
        var result = new UpdateCustomerRequestValidator().Validate(new UpdateCustomerRequest("Klinika", null, null, null, null, currency, true, 1));

        Assert.Contains(result.Errors, error => error.PropertyName == nameof(UpdateCustomerRequest.DefaultCurrency));
    }

    [Fact]
    public void LimitsAreEnforced()
    {
        var result = new CreateCustomerRequestValidator().Validate(new CreateCustomerRequest(
            new string('a', CustomerLimits.MaxNameLength + 1), null, new string('1', CustomerLimits.MaxPhoneLength + 1), null, new string('a', CustomerLimits.MaxAddressLength + 1), "EUR"));

        Assert.Equal(
            [nameof(CreateCustomerRequest.Address), nameof(CreateCustomerRequest.Name), nameof(CreateCustomerRequest.Phone)],
            result.Errors.Select(error => error.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ADentistNeedsANonBlankName()
    {
        var result = new CreateDentistRequestValidator().Validate(new CreateDentistRequest("   ", null, "jo-email"));

        Assert.Equal(
            [nameof(CreateDentistRequest.Email), nameof(CreateDentistRequest.FullName)],
            result.Errors.Select(error => error.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }
}
