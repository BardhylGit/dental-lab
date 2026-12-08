using DentalLab.Application.Audit;
using DentalLab.Application.Settings;

namespace DentalLab.Application.Tests.Settings;

public sealed class SettingsValidationTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("AL47 2121 1009 0000 0002 3569 8741", true)]
    [InlineData("al47212110090000000235698741", true)]
    [InlineData("DE89 3704 0044 0532 0130 00", true)]
    [InlineData("AL48 2121 1009 0000 0002 3569 8741", false)] // wrong check digits
    [InlineData("AL47-2121", false)]
    [InlineData("1234567890123456", false)]
    public void IbansAreCheckedForShapeAndCheckDigits(string? iban, bool valid) =>
        Assert.Equal(valid, BankFormats.IsValidIban(iban));

    [Theory]
    [InlineData(null, true)]
    [InlineData("COBADEFFXXX", true)]
    [InlineData("cobadeff", true)]
    [InlineData("COBADE", false)]
    [InlineData("COBADEFFXX", false)]
    public void SwiftCodesHaveEightOrElevenCharacters(string? swift, bool valid) =>
        Assert.Equal(valid, BankFormats.IsValidSwift(swift));

    [Fact]
    public void ABankAccountWithDetailsNeedsAnIban()
    {
        var result = new BankAccountDetailsValidator().Validate(new BankAccountDetails("Banka", null, null));

        Assert.Contains(result.Errors, error => error.PropertyName == nameof(BankAccountDetails.Iban));
    }

    [Fact]
    public void AnEmptyBankAccountIsValid() =>
        Assert.True(new BankAccountDetailsValidator().Validate(new BankAccountDetails(null, null, null)).IsValid);

    [Fact]
    public void TheAuditFilterRejectsAnInvertedTimeRange()
    {
        var now = DateTimeOffset.UtcNow;

        Assert.False(new AuditListFilterValidator().Validate(new AuditListFilter { From = now, To = now.AddMinutes(-1) }).IsValid);
        Assert.True(new AuditListFilterValidator().Validate(new AuditListFilter { From = now, To = now.AddMinutes(1) }).IsValid);
    }
}
