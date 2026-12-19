using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Application.Billing;
using DentalLab.Application.Identity;

namespace DentalLab.Application.Tests.Billing;

public sealed class PaymentContractTests
{
    private static readonly DateOnly Today = new(2026, 12, 19);

    [Fact]
    public void AValidPaymentPasses()
    {
        Assert.True(Validate(Payment("ALL", 100m, (Guid.NewGuid(), 60m), (Guid.NewGuid(), 40m))).IsValid);
        Assert.True(Validate(Payment("EUR", 125.35m, (Guid.NewGuid(), 125.35m))).IsValid);
    }

    [Theory]
    [InlineData("ALL", "0")]
    [InlineData("ALL", "-5")]
    [InlineData("ALL", "10.5")] // ALL has no decimals
    [InlineData("EUR", "10.005")]
    [InlineData("EUR", "0")]
    public void TheAmountIsPositiveAtTheCurrencyScaleAndNeverRounded(string currency, string amount)
    {
        var value = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
        AssertInvalid(Payment(currency, value, (Guid.NewGuid(), value)), "amount");
    }

    [Fact]
    public void AllocationAmountsArePositiveAtTheCurrencyScale()
    {
        AssertInvalid(Payment("ALL", 100m, (Guid.NewGuid(), 100.5m), (Guid.NewGuid(), -0.5m)), "allocations[0].amount");
        AssertInvalid(Payment("ALL", 100m, (Guid.NewGuid(), 100m), (Guid.NewGuid(), 0m)), "allocations[1].amount");
    }

    [Fact]
    public void TheAllocationsAddUpToTheAmountExactly()
    {
        AssertInvalid(Payment("ALL", 100m, (Guid.NewGuid(), 60m), (Guid.NewGuid(), 39m)), "allocations");
        AssertInvalid(Payment("EUR", 10m, (Guid.NewGuid(), 10.01m)), "allocations");
        Assert.True(Validate(Payment("EUR", 10.00m, (Guid.NewGuid(), 5.5m), (Guid.NewGuid(), 4.50m))).IsValid);
    }

    [Fact]
    public void APaymentIsAllocatedToOneTo50DistinctInvoices()
    {
        var id = Guid.NewGuid();
        AssertInvalid(Payment("ALL", 100m), "allocations");
        AssertInvalid(Payment("ALL", 100m, (id, 50m), (id, 50m)), "allocations");
        AssertInvalid(Payment("ALL", 100m, (Guid.Empty, 100m)), "allocations");
        AssertInvalid(Payment("ALL", 51m, [.. Enumerable.Range(0, PaymentLimits.MaxAllocations + 1).Select(_ => (Guid.NewGuid(), 1m))]), "allocations");
        Assert.True(Validate(Payment("ALL", 50m, [.. Enumerable.Range(0, PaymentLimits.MaxAllocations).Select(_ => (Guid.NewGuid(), 1m))])).IsValid);
    }

    [Theory]
    [InlineData("USD")]
    [InlineData("eur")]
    [InlineData("")]
    public void TheCurrencyIsAllOrEur(string currency) => AssertInvalid(Payment(currency, 100m, (Guid.NewGuid(), 100m)), "currency");

    [Theory]
    [InlineData("Card")]
    [InlineData("cash")]
    [InlineData("")]
    public void TheMethodIsCashBankTransferOrOther(string method) => AssertInvalid(Payment("ALL", 100m, (Guid.NewGuid(), 100m)) with { Method = method }, "method");

    [Fact]
    public void ThePaymentDateIsRequiredAndNotAbsurdlyOld()
    {
        AssertInvalid(Payment("ALL", 100m, (Guid.NewGuid(), 100m)) with { PaymentDate = null }, "paymentDate");
        AssertInvalid(Payment("ALL", 100m, (Guid.NewGuid(), 100m)) with { PaymentDate = new DateOnly(1999, 12, 31) }, "paymentDate");
        Assert.True(Validate(Payment("ALL", 100m, (Guid.NewGuid(), 100m)) with { PaymentDate = new DateOnly(2000, 1, 1) }).IsValid); // past dates are allowed; the future is refused by the service (business today)
    }

    [Fact]
    public void ReferenceAndNotesAreBounded()
    {
        AssertInvalid(Payment("ALL", 100m, (Guid.NewGuid(), 100m)) with { Reference = new string('r', 101) }, "reference");
        AssertInvalid(Payment("ALL", 100m, (Guid.NewGuid(), 100m)) with { Notes = new string('n', 2001) }, "notes");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ReversingNeedsAReason(string? reason) =>
        Assert.Equal("Reason", Assert.Single(new ReversePaymentRequestValidator().Validate(new ReversePaymentRequest(reason!, 1)).Errors).PropertyName);

    [Fact]
    public void TheReversalReasonIsAtMost500CharactersAfterTrimming()
    {
        var validator = new ReversePaymentRequestValidator();
        Assert.True(validator.Validate(new ReversePaymentRequest("  " + new string('a', 500) + "  ", 1)).IsValid);
        Assert.False(validator.Validate(new ReversePaymentRequest(new string('a', 501), 1)).IsValid);
    }

    [Fact]
    public void ListFiltersUseKnownValuesAndAnOrderedDateRange()
    {
        var validator = new PaymentListFilterValidator();
        Assert.True(validator.Validate(new PaymentListFilter { Status = "Reversed", Method = "BankTransfer", Currency = "EUR" }).IsValid);
        Assert.False(validator.Validate(new PaymentListFilter { Status = "Deleted" }).IsValid);
        Assert.False(validator.Validate(new PaymentListFilter { Method = "Card" }).IsValid);
        Assert.False(validator.Validate(new PaymentListFilter { Currency = "USD" }).IsValid);
        Assert.False(validator.Validate(new PaymentListFilter { PaymentDateFrom = Today, PaymentDateTo = Today.AddDays(-1) }).IsValid);
        Assert.False(new OutstandingInvoiceFilterValidator().Validate(new OutstandingInvoiceFilter { Currency = "USD" }).IsValid);
        Assert.False(new CustomerBalanceQueryValidator().Validate(new CustomerBalanceQuery()).IsValid);
    }

    [Fact]
    public void RecordingIsAPriceEventAndReversalIsNot()
    {
        Assert.Contains(AuditActions.PaymentRecorded, AuditActions.All);
        Assert.Contains(AuditActions.PaymentReversed, AuditActions.All);
        Assert.Contains(AuditEntityTypes.Payment, AuditEntityTypes.All);
        Assert.Equal(Permissions.PricesView, AuditValueProtection.RequiredPermission(AuditActions.PaymentRecorded));
        Assert.Null(AuditValueProtection.RequiredPermission(AuditActions.PaymentReversed));
    }

    [Fact]
    public void ARecordedPaymentShowsItsInvoicesButNoAmountsWithoutPricesView()
    {
        const string changes = """{"customerId":"c1","currency":"ALL","amount":83355,"method":"Cash","paymentDate":"2026-12-19","allocationCount":2,"invoiceNumbers":"INV-2026-00001, INV-2026-00002","allocations":"INV-2026-00001=50000, INV-2026-00002=33355"}""";

        var redacted = JsonDocument.Parse(AuditValueProtection.ForCaller(AuditActions.PaymentRecorded, changes, _ => false)!).RootElement;

        Assert.Equal("Cash", redacted.GetProperty("method").GetString());
        Assert.Equal("2026-12-19", redacted.GetProperty("paymentDate").GetString());
        Assert.Equal(2, redacted.GetProperty("allocationCount").GetInt32());
        Assert.Equal("INV-2026-00001, INV-2026-00002", redacted.GetProperty("invoiceNumbers").GetString());
        Assert.True(redacted.GetProperty("amountChanged").GetBoolean());
        Assert.False(redacted.TryGetProperty("allocations", out _));
        Assert.DoesNotContain("83355", redacted.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("33355", redacted.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public void PaymentPermissionsExistInTheCatalog()
    {
        Assert.Contains(Permissions.PaymentsView, Permissions.All);
        Assert.Contains(Permissions.PaymentsManage, Permissions.All);
        Assert.Contains(Permissions.PaymentsReverse, Permissions.All);
    }

    private static FluentValidation.Results.ValidationResult Validate(RecordPaymentRequest request) => new RecordPaymentRequestValidator().Validate(request);

    private static void AssertInvalid(RecordPaymentRequest request, string field)
    {
        var result = Validate(request);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => string.Equals(error.PropertyName, field, StringComparison.OrdinalIgnoreCase));
    }

    private static RecordPaymentRequest Payment(string currency, decimal amount, params (Guid InvoiceId, decimal Amount)[] allocations) =>
        new(Guid.NewGuid(), currency, amount, "Cash", Today, null, null, [.. allocations.Select(allocation => new PaymentAllocationRequest(allocation.InvoiceId, allocation.Amount))]);
}
