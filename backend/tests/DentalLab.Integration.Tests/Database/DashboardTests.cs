using System.Globalization;
using System.Net;
using System.Text.Json;
using DentalLab.Application.Identity;
using DentalLab.Application.Reporting;
using DentalLab.Domain.Common;
using DentalLab.Infrastructure.Persistence;
using DentalLab.Infrastructure.Reporting;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The dashboard (T31) through the real API and PostgreSQL: the permission of every section (no financial
/// figure without the invoice/payment and price permissions), order indicators by Europe/Tirane business
/// date (due today, overdue, deadlines; cancelled and delivered orders excluded), per-currency invoiced,
/// collected and outstanding amounts with payments, reversals and cancellations, and the day and month
/// boundaries of the business calendar. Also the order-list filter used by the inventory order picker.
/// </summary>
public sealed partial class InvoiceTests
{
    // ---- Permissions -------------------------------------------------------------------------------------

    [Fact]
    public async Task DashboardNeedsDashboardViewAndEachSectionNeedsItsOwnPermissions()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        await CreateDueOrderAsync(admin, setup, Day(0));
        var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 1));
        await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 10000m, (Id(invoice), 10000m));

        await CreateUserAsync("noDashboard", await CreateRoleAsync("Pa panel", Permissions.OrdersView, Permissions.InvoicesView, Permissions.PaymentsView, Permissions.PricesView));
        await CreateUserAsync("dashboardOnly", await CreateRoleAsync("Vetëm panel", Permissions.DashboardView));
        await CreateUserAsync("orders", await CreateRoleAsync("Porosi", Permissions.DashboardView, Permissions.OrdersView, Permissions.PricesView));
        await CreateUserAsync("billingNoPrices", await CreateRoleAsync("Faturim pa çmime", Permissions.DashboardView, Permissions.InvoicesView, Permissions.PaymentsView));
        await CreateUserAsync("invoices", await CreateRoleAsync("Fatura", Permissions.DashboardView, Permissions.InvoicesView, Permissions.PricesView));
        var paymentsRole = await CreateRoleAsync("Pagesa", Permissions.DashboardView, Permissions.PaymentsView, Permissions.PricesView);
        await CreateUserAsync("payments", paymentsRole);

        using (var anonymous = await GetAsync(NewClient(), "/api/dashboard"))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var forbidden = await GetAsync(await SignInAsync("noDashboard"), "/api/dashboard"))
        {
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        string[] amounts = ["39517", "10000", "29517"];

        var dashboardOnly = await GetJsonAsync(await SignInAsync("dashboardOnly"), "/api/dashboard");
        Assert.Equal(Today, dashboardOnly.GetProperty("today").GetString());
        Assert.False(dashboardOnly.TryGetProperty("orders", out _));
        Assert.False(dashboardOnly.TryGetProperty("finance", out _));

        // Orders.View: indicators without amounts (Prices.View alone never adds a financial section).
        var orders = await GetJsonAsync(await SignInAsync("orders"), "/api/dashboard");
        Assert.Equal(1, orders.GetProperty("orders").GetProperty("dueToday").GetInt32());
        Assert.False(orders.TryGetProperty("finance", out _));
        AssertContainsNone(orders.GetRawText(), amounts);

        // Invoices and payments without Prices.View: no financial figure at all.
        var billingNoPrices = await GetJsonAsync(await SignInAsync("billingNoPrices"), "/api/dashboard");
        Assert.False(billingNoPrices.TryGetProperty("finance", out _));
        Assert.False(billingNoPrices.TryGetProperty("orders", out _));
        AssertContainsNone(billingNoPrices.GetRawText(), amounts);

        // Invoices.View + Prices.View: invoiced only.
        var invoices = (await GetJsonAsync(await SignInAsync("invoices"), "/api/dashboard")).GetProperty("finance");
        Assert.Equal("39517", invoices.GetProperty("invoiced")[0].GetProperty("amount").GetRawText());
        Assert.False(invoices.TryGetProperty("collected", out _));
        Assert.False(invoices.TryGetProperty("outstanding", out _));
        AssertContainsNone(invoices.GetRawText(), ["10000", "29517"]);

        // Payments.View + Prices.View: collected and outstanding only.
        var payments = (await GetJsonAsync(await SignInAsync("payments"), "/api/dashboard")).GetProperty("finance");
        Assert.False(payments.TryGetProperty("invoiced", out _));
        Assert.Equal("10000", payments.GetProperty("collected")[0].GetProperty("amount").GetRawText());
        Assert.Equal("29517", payments.GetProperty("outstanding")[0].GetProperty("amount").GetRawText());

        // A role change applies on the next request (permissions are read from the database each time).
        using var revoke = await SetRolePermissionsAsync(admin, paymentsRole,Permissions.DashboardView, Permissions.PaymentsView);
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.False((await GetJsonAsync(await SignInAsync("payments"), "/api/dashboard")).TryGetProperty("finance", out _));
    }

    // ---- Orders ------------------------------------------------------------------------------------------

    [Fact]
    public async Task OrderIndicatorsCountOpenOrdersByBusinessDateAndExcludeCancelledAndDeliveredOrders()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);

        var dueToday = await CreateDueOrderAsync(admin, setup, Day(0));
        var overdue = await DriveAsync(admin, await CreateDueOrderAsync(admin, setup, Day(-1)), IP);
        var readyTomorrow = await DriveAsync(admin, await CreateDueOrderAsync(admin, setup, Day(1)), R);
        await CreateDueOrderAsync(admin, setup, null); // open, no deadline
        var lastInWindow = await CreateDueOrderAsync(admin, setup, Day(DashboardLimits.DeadlineWindowDays));
        await CreateDueOrderAsync(admin, setup, Day(DashboardLimits.DeadlineWindowDays + 1)); // open, beyond the list
        var cancelled = await CreateDueOrderAsync(admin, setup, Day(-1));
        using (var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(cancelled)}/cancel", new { reason = "Anuluar nga klienti", version = Version(cancelled) }))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        await DriveAsync(admin, await CreateDueOrderAsync(admin, setup, Day(-2)), D); // delivered late: not open any more

        var orders = (await GetJsonAsync(admin, "/api/dashboard")).GetProperty("orders");
        Assert.Equal(6, orders.GetProperty("active").GetInt32());
        Assert.Equal(1, orders.GetProperty("dueToday").GetInt32());
        Assert.Equal(1, orders.GetProperty("overdue").GetInt32());
        Assert.Equal(1, orders.GetProperty("ready").GetInt32());
        Assert.Equal(4, orders.GetProperty("deadlineCount").GetInt32());

        var deadlines = orders.GetProperty("deadlines");
        Assert.Equal(
            [Id(overdue), Id(dueToday), Id(readyTomorrow), Id(lastInWindow)],
            deadlines.EnumerateArray().Select(Id).ToArray());
        Assert.Equal(Day(-1), deadlines[0].GetProperty("dueDate").GetString());
        Assert.Equal(IP, deadlines[0].GetProperty("status").GetString());
        Assert.Equal("Klinika Alfa", deadlines[0].GetProperty("customerName").GetString());
        Assert.Equal(dueToday.GetProperty("number").GetString(), deadlines[1].GetProperty("number").GetString());

        // No amounts and no patient data in the order section.
        Assert.DoesNotContain("total", orders.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("patient", orders.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheDeadlineListIsCappedWhileTheCountsCoverEveryOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        for (var i = 0; i < DashboardLimits.MaxDeadlines + 2; i++)
        {
            await CreateDueOrderAsync(admin, setup, Day(-1 - (i % 3)));
        }

        var orders = (await GetJsonAsync(admin, "/api/dashboard")).GetProperty("orders");
        Assert.Equal(DashboardLimits.MaxDeadlines + 2, orders.GetProperty("overdue").GetInt32());
        Assert.Equal(DashboardLimits.MaxDeadlines + 2, orders.GetProperty("deadlineCount").GetInt32());
        var dates = orders.GetProperty("deadlines").EnumerateArray().Select(deadline => deadline.GetProperty("dueDate").GetString()!).ToList();
        Assert.Equal(DashboardLimits.MaxDeadlines, dates.Count);
        Assert.Equal(dates.Order(StringComparer.Ordinal), dates); // earliest first
        Assert.Equal(Day(-3), dates[0]);
    }

    // ---- Finance -----------------------------------------------------------------------------------------

    [Fact]
    public async Task FinancialFiguresArePerCurrencyAndFollowIssuedInvoicesAndActivePaymentsOnly()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();

        var all = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 1)); // 39517
        var eur = await IssuedDirectAsync(admin, setup.CustomerId, "EUR", Line(setup.CrownId, 1)); // 125.35
        await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 5))); // a draft counts nowhere
        await CancelInvoiceAsync(admin, await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1))); // nor does a cancelled invoice

        var empty = (await GetJsonAsync(admin, "/api/dashboard")).GetProperty("finance");
        AssertAmounts(empty.GetProperty("collected"), "0", "0");
        AssertAmounts(empty.GetProperty("outstanding"), "39517", "125.35");

        await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 10000m, (Id(all), 10000m));
        await RecordPaymentAsync(admin, setup.CustomerId, "EUR", 25.35m, (Id(eur), 25.35m));
        var reversed = await RecordPaymentAsync(admin, setup.CustomerId, "EUR", 50m, (Id(eur), 50m));
        await ReversePaymentAsync(admin, reversed, "Gabim në shumë"); // a reversed payment counts nowhere

        // Received before this business month: still reduces what is owed, but isn't collected this month.
        var periodStart = new DateOnly(BusinessCalendar.Today(TimeProvider.System).Year, BusinessCalendar.Today(TimeProvider.System).Month, 1);
        await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 5000m, [(Id(all), 5000m)], "BankTransfer", Iso(periodStart.AddDays(-1)), "TRF-1");
        await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 1000m, [(Id(all), 1000m)], "Cash", Iso(periodStart), "ARK-1");

        var dashboard = await GetJsonAsync(admin, "/api/dashboard");
        var finance = dashboard.GetProperty("finance");
        Assert.Equal(Iso(periodStart), finance.GetProperty("periodStart").GetString());
        Assert.Equal(Today, finance.GetProperty("periodEnd").GetString());
        AssertAmounts(finance.GetProperty("invoiced"), "39517", "125.35");
        AssertAmounts(finance.GetProperty("collected"), "11000", "25.35");
        AssertAmounts(finance.GetProperty("outstanding"), "23517", "100.00");

        // The same derivation as the customer balance (T26): nothing stored, nothing added across currencies.
        var balances = (await GetJsonAsync(admin, $"/api/payments/balances?customerId={setup.CustomerId}")).GetProperty("balances");
        Assert.Equal(balances[0].GetProperty("outstandingAmount").GetRawText(), finance.GetProperty("outstanding")[0].GetProperty("amount").GetRawText());
        Assert.Equal(balances[1].GetProperty("outstandingAmount").GetRawText(), finance.GetProperty("outstanding")[1].GetProperty("amount").GetRawText());
        Assert.DoesNotContain("23617", dashboard.GetRawText(), StringComparison.Ordinal); // 23517 + 100: never summed

        // Paying the rest settles it; cancelling is refused while payments are active (T26), so nothing else changes.
        await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 23517m, (Id(all), 23517m));
        AssertAmounts((await GetJsonAsync(admin, "/api/dashboard")).GetProperty("finance").GetProperty("outstanding"), "0", "100.00");
    }

    // ---- Business calendar boundaries --------------------------------------------------------------------

    [Fact]
    public async Task DayAndMonthBoundariesFollowTheEuropeTiraneBusinessCalendar()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var today = BusinessCalendar.Today(TimeProvider.System);
        await CreateDueOrderAsync(admin, setup, Iso(today));
        var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1)); // 4321, issued today
        await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 321m, (Id(invoice), 321m));

        // Midnight in Tirane is 22:00 or 23:00 UTC of the previous calendar day: the UTC date is never used.
        var midnight = StartOfBusinessDay(today);
        Assert.NotEqual(DateOnly.FromDateTime(midnight.UtcDateTime), today);

        var startOfToday = await DashboardAtAsync(midnight);
        Assert.Equal(today, startOfToday.Today);
        Assert.Equal((1, 0), (startOfToday.Orders!.DueToday, startOfToday.Orders.Overdue));

        var lastSecondOfYesterday = await DashboardAtAsync(midnight.AddSeconds(-1));
        Assert.Equal(today.AddDays(-1), lastSecondOfYesterday.Today);
        Assert.Equal((0, 0, 1), (lastSecondOfYesterday.Orders!.DueToday, lastSecondOfYesterday.Orders.Overdue, lastSecondOfYesterday.Orders.DeadlineCount));

        var tomorrow = await DashboardAtAsync(StartOfBusinessDay(today.AddDays(1)));
        Assert.Equal((0, 1), (tomorrow.Orders!.DueToday, tomorrow.Orders.Overdue));

        // The business month: the last second of this month still counts today's invoice and payment...
        var nextMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
        var endOfMonth = await DashboardAtAsync(StartOfBusinessDay(nextMonth).AddSeconds(-1));
        Assert.Equal(4321m, endOfMonth.Finance!.Invoiced![0].Amount);
        Assert.Equal(321m, endOfMonth.Finance.Collected![0].Amount);

        // ...the first second of the next one starts a new period; what is owed doesn't depend on the period.
        var startOfNextMonth = await DashboardAtAsync(StartOfBusinessDay(nextMonth));
        Assert.Equal(nextMonth, startOfNextMonth.Finance!.PeriodStart);
        Assert.Equal(0m, startOfNextMonth.Finance.Invoiced![0].Amount);
        Assert.Equal(0m, startOfNextMonth.Finance.Collected![0].Amount);
        Assert.Equal(4000m, startOfNextMonth.Finance.Outstanding![0].Amount);
    }

    // ---- Order list filter for the inventory order picker ---------------------------------------------------

    [Fact]
    public async Task TheOrderListCanLeaveOutCancelledOrdersBeforePaging()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var delivered = await DriveAsync(admin, await CreateDueOrderAsync(admin, setup, null), D);
        for (var i = 0; i < 3; i++)
        {
            var order = await CreateDueOrderAsync(admin, setup, null);
            using var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(order)}/cancel", new { reason = "Anuluar", version = Version(order) });
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        // The newest page of two is all cancelled without the filter; with it, the older eligible order is found.
        var all = await GetJsonAsync(admin, "/api/orders?page=1&pageSize=2");
        Assert.Equal(4, all.GetProperty("totalCount").GetInt32());
        Assert.All(all.GetProperty("items").EnumerateArray(), order => Assert.Equal("Cancelled", order.GetProperty("status").GetString()));

        var eligible = await GetJsonAsync(admin, "/api/orders?page=1&pageSize=2&excludeCancelled=true");
        Assert.Equal(1, eligible.GetProperty("totalCount").GetInt32());
        Assert.Equal(Id(delivered), Id(eligible.GetProperty("items")[0]));
    }

    // ---- Helpers -----------------------------------------------------------------------------------------

    /// <summary>A business date relative to today (Europe/Tirane), as yyyy-MM-dd.</summary>
    private static string Day(int offset) => Iso(BusinessCalendar.Today(TimeProvider.System).AddDays(offset));

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The instant a business day starts in Tirane.</summary>
    private static DateTimeOffset StartOfBusinessDay(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, BusinessCalendar.TimeZone.GetUtcOffset(local));
    }

    /// <summary>An ALL Pending order received 30 days ago with the given due date (or none).</summary>
    private static async Task<JsonElement> CreateDueOrderAsync(HttpClient client, Setup setup, string? dueDate)
    {
        var body = new
        {
            customerId = setup.CustomerId,
            currency = "ALL",
            receivedDate = Day(-30),
            dueDate,
            items = new[] { Line(setup.ModelId, 1) },
        };
        using var response = await SendKeyedAsync(client, HttpMethod.Post, "/api/orders", body, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>The dashboard as a full-permission caller would see it at <paramref name="instant"/>.</summary>
    private async Task<DashboardResponse> DashboardAtAsync(DateTimeOffset instant)
    {
        using var scope = Factory.Services.CreateScope();
        var service = new DashboardService(scope.ServiceProvider.GetRequiredService<DentalLabDbContext>(), new TestClock(instant));
        return await service.GetAsync(new DashboardCaller(CanSeeOrders: true, CanSeeInvoices: true, CanSeePayments: true, CanSeePrices: true), CancellationToken.None);
    }

    private static void AssertAmounts(JsonElement amounts, string all, string eur)
    {
        Assert.Equal(2, amounts.GetArrayLength());
        Assert.Equal("ALL", amounts[0].GetProperty("currency").GetString());
        Assert.Equal(all, amounts[0].GetProperty("amount").GetRawText());
        Assert.Equal("EUR", amounts[1].GetProperty("currency").GetString());
        Assert.Equal(eur, amounts[1].GetProperty("amount").GetRawText());
    }
}
