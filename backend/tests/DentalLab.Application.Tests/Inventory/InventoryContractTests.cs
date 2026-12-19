using System.Globalization;
using DentalLab.Application.Audit;
using DentalLab.Application.Identity;
using DentalLab.Application.Inventory;

namespace DentalLab.Application.Tests.Inventory;

public sealed class InventoryContractTests
{
    private static decimal? Parse(string? value) => value is null ? null : decimal.Parse(value, CultureInfo.InvariantCulture);

    private static CreateMaterialRequest Material(int decimals = 3, string? minimum = null, string code = "ZR-01") =>
        new(code, "Disk zirkoni", "copë", decimals, Parse(minimum), null, null, TracksBatches: true);

    // ---- Materials ------------------------------------------------------------------------------

    [Theory]
    [InlineData(" zr-01 ", "ZR-01")]
    [InlineData(null, "")]
    public void CodesAreTrimmedAndUpperCased(string? input, string expected) =>
        Assert.Equal(expected, InventoryFormats.NormalizeCode(input));

    [Theory]
    [InlineData("ZR-01", true)]
    [InlineData("zr_01.b", true)]
    [InlineData("-ZR", false)]
    [InlineData("Z R", false)]
    [InlineData("", false)]
    public void CodesHaveLettersDigitsAndSeparators(string code, bool valid) =>
        Assert.Equal(valid, InventoryFormats.IsValidCode(code));

    [Fact]
    public void AValidMaterialPasses() =>
        Assert.True(new CreateMaterialRequestValidator().Validate(Material(minimum: "2.5")).IsValid);

    [Fact]
    public void MaterialFieldsAreRequiredAndLimited()
    {
        var result = new UpdateMaterialRequestValidator().Validate(
            new UpdateMaterialRequest(new string('Z', InventoryLimits.MaxCodeLength + 1), " ", "", 4, null, null, null, false, true, 1));

        Assert.Equal(
            [nameof(UpdateMaterialRequest.Code), nameof(UpdateMaterialRequest.Name), nameof(UpdateMaterialRequest.QuantityDecimals), nameof(UpdateMaterialRequest.Unit)],
            result.Errors.Select(error => error.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(0, null, true)]
    [InlineData(0, "0", true)]
    [InlineData(0, "5", true)]
    [InlineData(0, "5.5", false)]
    [InlineData(1, "2.5", true)]
    [InlineData(1, "2.55", false)]
    [InlineData(3, "0.125", true)]
    [InlineData(3, "0.1255", false)]
    [InlineData(3, "-1", false)]
    public void TheMinimumQuantityFollowsTheUnitsDecimals(int decimals, string? minimum, bool valid)
    {
        var result = new CreateMaterialRequestValidator().Validate(Material(decimals, minimum));

        Assert.Equal(valid, result.IsValid);
        if (!valid)
        {
            Assert.Equal(nameof(CreateMaterialRequest.MinimumQuantity), Assert.Single(result.Errors).PropertyName);
        }
    }

    // ---- Cost -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("0", "ALL", true)]
    [InlineData("1500", "ALL", true)]
    [InlineData("12.50", "EUR", true)]
    [InlineData("1500.5", "ALL", false)]
    [InlineData("12.505", "EUR", false)]
    [InlineData("-1", "ALL", false)]
    [InlineData("10", "USD", false)]
    [InlineData("10", "eur", false)]
    [InlineData("10", null, false)]
    [InlineData(null, "ALL", false)]
    public void ACostHasBothValuesInTheCurrencyScaleOrNeither(string? amount, string? currency, bool valid) =>
        Assert.Equal(valid, new UpdateMaterialCostRequestValidator().Validate(new UpdateMaterialCostRequest(Parse(amount), currency, 1)).IsValid);

    // ---- Suppliers and batches ------------------------------------------------------------------

    [Fact]
    public void SupplierFieldsAreValidated()
    {
        Assert.True(new CreateSupplierRequestValidator().Validate(new CreateSupplierRequest("Dental Depo", "+355 69 000 0000", "info@depo.al", "Tiranë")).IsValid);
        Assert.True(new CreateSupplierRequestValidator().Validate(new CreateSupplierRequest("Dental Depo", null, " ", null)).IsValid);

        var result = new UpdateSupplierRequestValidator().Validate(
            new UpdateSupplierRequest(" ", new string('1', InventoryLimits.MaxPhoneLength + 1), "not-an-email", new string('a', InventoryLimits.MaxAddressLength + 1), true, 1));
        Assert.Equal(
            [nameof(UpdateSupplierRequest.Address), nameof(UpdateSupplierRequest.Email), nameof(UpdateSupplierRequest.Name), nameof(UpdateSupplierRequest.Phone)],
            result.Errors.Select(error => error.PropertyName).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("LOT-2027-01", true)]
    [InlineData(" ", false)]
    [InlineData("", false)]
    public void ABatchNeedsALotNumber(string lot, bool valid)
    {
        Assert.Equal(valid, new CreateMaterialBatchRequestValidator().Validate(new CreateMaterialBatchRequest(lot, null)).IsValid);
        Assert.Equal(valid, new UpdateMaterialBatchRequestValidator().Validate(new UpdateMaterialBatchRequest(lot, new DateOnly(2027, 5, 31), true, 1)).IsValid);
    }

    [Fact]
    public void LotNumbersLongerThanTheLimitAreRejected() =>
        Assert.False(new CreateMaterialBatchRequestValidator().Validate(new CreateMaterialBatchRequest(new string('L', InventoryLimits.MaxLotNumberLength + 1), null)).IsValid);

    // ---- Audit ----------------------------------------------------------------------------------

    [Fact]
    public void OnlyTheCostActionIsProtectedAndByMaterialsViewCost()
    {
        Assert.Equal(Permissions.MaterialsViewCost, AuditValueProtection.RequiredPermission(AuditActions.MaterialCostUpdated));

        foreach (var action in new[]
        {
            AuditActions.MaterialCreated, AuditActions.MaterialUpdated, AuditActions.MaterialDeleted,
            AuditActions.MaterialCategoryCreated, AuditActions.MaterialCategoryUpdated, AuditActions.MaterialCategoryDeleted,
            AuditActions.SupplierCreated, AuditActions.SupplierUpdated, AuditActions.SupplierDeleted,
            AuditActions.MaterialBatchCreated, AuditActions.MaterialBatchUpdated, AuditActions.MaterialBatchDeleted,
        })
        {
            Assert.Contains(action, AuditActions.All);
            Assert.Null(AuditValueProtection.RequiredPermission(action));
        }

        Assert.Contains(AuditActions.MaterialCostUpdated, AuditActions.All);
        Assert.Superset(
            new HashSet<string> { AuditEntityTypes.Material, AuditEntityTypes.MaterialCategory, AuditEntityTypes.Supplier, AuditEntityTypes.MaterialBatch },
            AuditEntityTypes.All.ToHashSet());
    }

    [Fact]
    public void CostValuesAreHiddenFromCallersWithoutMaterialsViewCost()
    {
        const string changes = """{"amount":{"from":null,"to":1500},"currency":{"from":null,"to":"ALL"}}""";

        Assert.Equal(changes, AuditValueProtection.ForCaller(AuditActions.MaterialCostUpdated, changes, permission => permission == Permissions.MaterialsViewCost));
        var hidden = AuditValueProtection.ForCaller(AuditActions.MaterialCostUpdated, changes, permission => permission == Permissions.PricesView);
        Assert.Equal("""{"amountChanged":true,"currencyChanged":true}""", hidden);
    }
}
