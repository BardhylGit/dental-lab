using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Payments (T26) through the real API and PostgreSQL: permissions and amount hiding, partial and full
/// payments with derived invoice state, multi-invoice allocation, overpayment, customer/currency
/// consistency, ALL/EUR separation, idempotent retries, concurrency, reversal, the invoice cancellation
/// guard deferred from T24, rollback, audit protection and the database guarantees.
/// </summary>
public sealed partial class InvoiceTests
{
    private const decimal CrownAll = 39517m;
    private const decimal CrownEur = 125.35m;

    // ---- Permissions and amount hiding ----------------------------------------------------------------

    [Fact]
    public async Task EveryPaymentEndpointRequiresItsPermissionsAndAmountsNeedPricesView()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 1));
        var payment = await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 10000m, (Id(invoice), 10000m));

        await CreateUserAsync("none", await CreateRoleAsync("Asgjë", Permissions.InvoicesView, Permissions.PricesView, Permissions.CustomersView));
        await CreateUserAsync("viewerNoPrices", await CreateRoleAsync("Shikues pagesash", Permissions.PaymentsView, Permissions.InvoicesView));
        await CreateUserAsync("managerNoPrices", await CreateRoleAsync("Arkëtar pa çmime", Permissions.PaymentsManage, Permissions.PaymentsView));
        await CreateUserAsync("manager", await CreateRoleAsync("Arkëtar", Permissions.PaymentsManage, Permissions.PaymentsView, Permissions.PricesView));
        var none = await SignInAsync("none");
        var viewerNoPrices = await SignInAsync("viewerNoPrices");
        var managerNoPrices = await SignInAsync("managerNoPrices");
        var manager = await SignInAsync("manager");

        using (var anonymous = await GetAsync(NewClient(), "/api/payments"))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        var forbiddenReads = new (HttpClient Client, string Path)[]
        {
            (none, "/api/payments"),
            (none, $"/api/payments/{Id(payment)}"),
            (none, "/api/payments/outstanding-invoices"),
            (none, $"/api/payments/balances?customerId={setup.CustomerId}"),
            (viewerNoPrices, "/api/payments/outstanding-invoices"),
            (viewerNoPrices, $"/api/payments/balances?customerId={setup.CustomerId}"),
        };
        foreach (var (client, path) in forbiddenReads)
        {
            using var forbidden = await GetAsync(client, path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        var body = PaymentBody(setup.CustomerId, "ALL", 1000m, (Id(invoice), 1000m));
        var forbiddenWrites = new (HttpClient Client, string Path, object Body)[]
        {
            (none, "/api/payments", body),
            (viewerNoPrices, "/api/payments", body),
            (managerNoPrices, "/api/payments", body),
            (manager, $"/api/payments/{Id(payment)}/reverse", new { reason = "Gabim", version = Version(payment) }),
            (viewerNoPrices, $"/api/payments/{Id(payment)}/reverse", new { reason = "Gabim", version = Version(payment) }),
        };
        foreach (var (client, path, requestBody) in forbiddenWrites)
        {
            using var response = await SendKeyedAsync(client, HttpMethod.Post, path, requestBody, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments"));
        Assert.Equal("Active", await Database.ScalarAsync<string>("SELECT \"Status\" FROM billing.payments"));

        // Payments.View without Prices.View: payments and the invoice payment status, never an amount.
        foreach (var path in new[] { "/api/payments", $"/api/payments/{Id(payment)}", $"/api/invoices/{Id(invoice)}", "/api/invoices" })
        {
            using var response = await GetAsync(viewerNoPrices, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            AssertContainsNone(text, ["\"amount\"", "\"paidAmount\"", "\"outstandingAmount\"", "\"total\"", "10000", "29517", "39517"]);
            if (path.StartsWith("/api/invoices", StringComparison.Ordinal))
            {
                Assert.Contains("\"PartiallyPaid\"", text, StringComparison.Ordinal);
            }
        }

        // Invoices.View without Payments.View: no payment state at all.
        using (var noPayments = await GetAsync(none, $"/api/invoices/{Id(invoice)}"))
        {
            Assert.DoesNotContain("\"payment\"", await noPayments.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // With Prices.View the amounts appear.
        var detail = await GetJsonAsync(manager, $"/api/payments/{Id(payment)}");
        Assert.Equal(10000m, detail.GetProperty("amount").GetDecimal());
        Assert.Equal(10000m, detail.GetProperty("allocations")[0].GetProperty("amount").GetDecimal());
    }

    // ---- Partial, full and multi-invoice payments -------------------------------------------------------

    [Fact]
    public async Task PartialAndFullPaymentsDeriveTheInvoiceStateAndNothingCanBeOverpaid()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 1));
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(invoice)}"), "Unpaid", 0m, CrownAll);

        var partial = await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 10000m, (Id(invoice), 10000m));
        Assert.Equal("Active", partial.GetProperty("status").GetString());
        Assert.Equal(Today, partial.GetProperty("paymentDate").GetString());
        Assert.Equal(invoice.GetProperty("number").GetString(), partial.GetProperty("allocations")[0].GetProperty("invoiceNumber").GetString());
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(invoice)}"), "PartiallyPaid", 10000m, 29517m);

        var open = await GetJsonAsync(admin, $"/api/payments/outstanding-invoices?customerId={setup.CustomerId}");
        Assert.Equal(1, open.GetProperty("totalCount").GetInt32());
        Assert.Equal(29517m, open.GetProperty("items")[0].GetProperty("outstandingAmount").GetDecimal());
        Assert.Equal("PartiallyPaid", open.GetProperty("items")[0].GetProperty("paymentStatus").GetString());

        // One more lek than owed is refused; nothing is stored.
        using (var over = await SendKeyedAsync(admin, HttpMethod.Post, "/api/payments", PaymentBody(setup.CustomerId, "ALL", 29518m, (Id(invoice), 29518m)), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(over, HttpStatusCode.Conflict, "payment_exceeds_outstanding");
        }

        // Paying exactly what is owed (a bank transfer dated in the past) settles it.
        var rest = await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 29517m, [(Id(invoice), 29517m)], method: "BankTransfer", paymentDate: "2026-01-15", reference: "TRF-7781");
        Assert.Equal("2026-01-15", rest.GetProperty("paymentDate").GetString());
        Assert.Equal("TRF-7781", rest.GetProperty("reference").GetString());
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(invoice)}"), "Paid", CrownAll, 0m);
        Assert.Equal("Paid", (await GetJsonAsync(admin, "/api/invoices")).GetProperty("items")[0].GetProperty("payment").GetProperty("status").GetString());
        Assert.Equal(0, (await GetJsonAsync(admin, "/api/payments/outstanding-invoices")).GetProperty("totalCount").GetInt32());

        using (var paidAgain = await SendKeyedAsync(admin, HttpMethod.Post, "/api/payments", PaymentBody(setup.CustomerId, "ALL", 1m, (Id(invoice), 1m)), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(paidAgain, HttpStatusCode.Conflict, "payment_exceeds_outstanding");
        }

        // A future payment date is refused (business today, Europe/Tirane).
        using (var future = await SendKeyedAsync(admin, HttpMethod.Post, "/api/payments", PaymentBody(setup.CustomerId, "ALL", 1m, [(Id(invoice), 1m)], paymentDate: "2999-01-01"), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(future, HttpStatusCode.BadRequest, "validation_failed");
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments"));
        Assert.Equal(CrownAll, await Database.ScalarAsync<decimal>("SELECT sum(\"Amount\") FROM billing.payment_allocations WHERE \"PaymentStatus\" = 'Active'"));

        // No balance or paid flag was stored on the invoice: its row (and version) are unchanged by payments.
        Assert.Equal(Version(invoice), Version(await GetJsonAsync(admin, $"/api/invoices/{Id(invoice)}")));
        Assert.Equal("Issued", await Database.ScalarAsync<string>($"SELECT \"Status\" FROM billing.invoices WHERE \"Id\" = '{Id(invoice)}'"));

        // Audit: amounts only with Prices.View; Audit.View alone sees the invoices and method.
        await CreateUserAsync("auditor", await CreateRoleAsync("Auditor", Permissions.AuditView));
        var auditor = await SignInAsync("auditor");
        var entries = (await GetJsonAsync(auditor, "/api/audit?action=payment.recorded")).GetProperty("items");
        Assert.Equal(2, entries.GetArrayLength());
        foreach (var entry in entries.EnumerateArray())
        {
            var changes = entry.GetProperty("changes").GetString()!;
            Assert.Contains(invoice.GetProperty("number").GetString()!, changes, StringComparison.Ordinal);
            AssertContainsNone(changes, ["10000", "29517", "TRF-7781"]);
        }

        Assert.Contains("29517", (await GetJsonAsync(admin, "/api/audit?action=payment.recorded")).GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE strpos(\"Changes\"::text, 'TRF-7781') > 0"));
    }

    [Fact]
    public async Task OnePaymentSettlesSeveralInvoicesOfOneCustomerAndCurrencyAtomically()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var first = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 1));
        var second = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 2)); // 8642
        var eur = await IssuedDirectAsync(admin, setup.CustomerId, "EUR", Line(setup.CrownId, 1));
        var otherCustomer = await CreateCustomerAsync(admin, "Klinika Beta");
        var foreign = await IssuedDirectAsync(admin, otherCustomer, "ALL", Line(setup.ModelId, 1));
        var draft = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));
        var cancelled = await CancelInvoiceAsync(admin, await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1)));

        var rejected = new (object Body, HttpStatusCode Status, string Code)[]
        {
            (PaymentBody(setup.CustomerId, "ALL", 48159m, (Id(first), CrownAll), (Id(eur), 8642m)), HttpStatusCode.Conflict, "payment_invoices_mismatch"),
            (PaymentBody(setup.CustomerId, "ALL", 48159m, (Id(first), CrownAll), (Id(foreign), 8642m)), HttpStatusCode.Conflict, "payment_invoices_mismatch"),
            (PaymentBody(setup.CustomerId, "EUR", 125.35m, (Id(eur), 125.35m)) with { CustomerId = otherCustomer }, HttpStatusCode.Conflict, "payment_invoices_mismatch"),
            (PaymentBody(setup.CustomerId, "ALL", 43838m, (Id(first), CrownAll), (Id(draft), 4321m)), HttpStatusCode.Conflict, "payment_invoice_not_payable"),
            (PaymentBody(setup.CustomerId, "ALL", 43838m, (Id(first), CrownAll), (Id(cancelled), 4321m)), HttpStatusCode.Conflict, "payment_invoice_not_payable"),
            (PaymentBody(setup.CustomerId, "ALL", 48160m, (Id(first), CrownAll), (Id(second), 8643m)), HttpStatusCode.Conflict, "payment_exceeds_outstanding"),
            (PaymentBody(setup.CustomerId, "ALL", 48159m, (Id(first), CrownAll), (Guid.NewGuid(), 8642m)), HttpStatusCode.BadRequest, "validation_failed"),
            (PaymentBody(setup.CustomerId, "ALL", 48158m, (Id(first), CrownAll), (Id(second), 8642m)), HttpStatusCode.BadRequest, "validation_failed"), // sum ≠ amount
            (PaymentBody(setup.CustomerId, "ALL", 48159.5m, (Id(first), 39517.5m), (Id(second), 8642m)), HttpStatusCode.BadRequest, "validation_failed"), // ALL decimals
        };
        foreach (var (requestBody, status, code) in rejected)
        {
            using var response = await SendKeyedAsync(admin, HttpMethod.Post, "/api/payments", requestBody, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(response, status, code);
        }

        // Every rejection left nothing behind: not even the allocations that were valid.
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payment_allocations"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" LIKE 'payment.%'"));

        var payment = await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 43159m, (Id(second), 8642m), (Id(first), 34517m));
        Assert.Equal(43159m, payment.GetProperty("amount").GetDecimal());
        var allocations = payment.GetProperty("allocations");
        Assert.Equal(2, allocations.GetArrayLength());
        Assert.Equal(first.GetProperty("number").GetString(), allocations[0].GetProperty("invoiceNumber").GetString()); // by number
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(first)}"), "PartiallyPaid", 34517m, 5000m);
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(second)}"), "Paid", 8642m, 0m);
        Assert.Equal(1, (await GetJsonAsync(admin, $"/api/payments?invoiceId={Id(second)}")).GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await GetJsonAsync(admin, $"/api/payments?invoiceId={Id(eur)}")).GetProperty("totalCount").GetInt32());
        Assert.Equal(
            $"{first.GetProperty("number").GetString()}, {second.GetProperty("number").GetString()}",
            await Database.ScalarAsync<string>("SELECT \"Changes\"->>'invoiceNumbers' FROM audit.entries WHERE \"Action\" = 'payment.recorded'"));
    }

    [Fact]
    public async Task AllAndEurBalancesStaySeparateAndAreDerivedFromIssuedInvoicesOnly()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var all = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 2)); // 79034
        var eur = await IssuedDirectAsync(admin, setup.CustomerId, "EUR", Line(setup.CrownId, 3)); // 376.05
        await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 5))); // a draft doesn't count
        await CancelInvoiceAsync(admin, await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1))); // nor does a cancelled invoice

        await RecordPaymentAsync(admin, setup.CustomerId, "EUR", 100.05m, (Id(eur), 100.05m));
        await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 79034m, (Id(all), 79034m));
        var reversed = await RecordPaymentAsync(admin, setup.CustomerId, "EUR", 76m, (Id(eur), 76m));
        await ReversePaymentAsync(admin, reversed, "Gabim në shumë"); // a reversed payment doesn't count

        var balance = await GetJsonAsync(admin, $"/api/payments/balances?customerId={setup.CustomerId}");
        var balances = balance.GetProperty("balances");
        Assert.Equal(2, balances.GetArrayLength());
        AssertBalance(balances[0], "ALL", "79034", "79034", "0", issued: 1, open: 0);
        AssertBalance(balances[1], "EUR", "376.05", "100.05", "276.00", issued: 1, open: 1);

        var open = await GetJsonAsync(admin, $"/api/payments/outstanding-invoices?customerId={setup.CustomerId}&currency=EUR");
        Assert.Equal(1, open.GetProperty("totalCount").GetInt32());
        Assert.Equal("276.00", open.GetProperty("items")[0].GetProperty("outstandingAmount").GetRawText());
        Assert.Equal(0, (await GetJsonAsync(admin, $"/api/payments/outstanding-invoices?customerId={setup.CustomerId}&currency=ALL")).GetProperty("totalCount").GetInt32());

        // A customer with nothing issued has no balances; an unknown customer is 404.
        var empty = await GetJsonAsync(admin, $"/api/payments/balances?customerId={await CreateCustomerAsync(admin, "Klinika Gama")}");
        Assert.Equal(0, empty.GetProperty("balances").GetArrayLength());
        using var unknown = await GetAsync(admin, $"/api/payments/balances?customerId={Guid.NewGuid()}");
        await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.NotFound, "not_found");

        // An EUR payment can never be allocated to an ALL invoice (and the reverse).
        using var mixed = await SendKeyedAsync(admin, HttpMethod.Post, "/api/payments", PaymentBody(setup.CustomerId, "EUR", 10m, (Id(all), 10m)), Guid.NewGuid());
        await ProblemDetailsAssert.IsProblemAsync(mixed, HttpStatusCode.Conflict, "payment_invoices_mismatch");
    }

    // ---- Idempotency ----------------------------------------------------------------------------------

    [Fact]
    public async Task RetriesWithTheSameKeyReturnTheOriginalPaymentAndAReusedKeyIsRefused()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 1));
        var key = Guid.NewGuid();
        var body = PaymentBody(setup.CustomerId, "ALL", 15000m, (Id(invoice), 15000m));

        var original = await RecordPaymentAsync(admin, body, key);
        var retry = await RecordPaymentAsync(admin, body with { Notes = null }, key); // the same request again
        Assert.Equal(original.GetRawText(), retry.GetRawText());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'payment.recorded'"));

        await CreateUserAsync("cashier", await CreateRoleAsync("Arkëtar", Permissions.PaymentsManage, Permissions.PaymentsView, Permissions.PricesView));
        var cashier = await SignInAsync("cashier");
        var reused = new (HttpClient Client, object Body)[]
        {
            (admin, body with { Amount = 15001m, Allocations = [new AllocationBody(Id(invoice), 15001m)] }),
            (admin, body with { Method = "Other" }),
            (cashier, body), // the same request by another user
        };
        foreach (var (client, requestBody) in reused)
        {
            using var response = await SendKeyedAsync(client, HttpMethod.Post, "/api/payments", requestBody, key);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        using (var missing = await SendKeyedAsync(admin, HttpMethod.Post, "/api/payments", body, null))
        {
            await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.BadRequest, "validation_failed");
        }

        // Five identical requests at once (one double-click storm): one payment, the same answer for all.
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        var stormKey = Guid.NewGuid().ToString();
        var storm = PaymentBody(setup.CustomerId, "ALL", 5000m, (Id(invoice), 5000m));
        var responses = await RaceInvoiceAsync(Id(invoice), [.. Enumerable.Range(0, 5).Select(_ => (Func<Task<HttpResponseMessage>>)(() =>
            SendRawAsync(admin, HttpMethod.Post, "/api/payments", storm, stormKey, token)))]);
        try
        {
            var ids = new HashSet<Guid>();
            foreach (var response in responses)
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                ids.Add((await JsonAsync(response)).GetProperty("id").GetGuid());
            }

            Assert.Single(ids);
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments"));
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(invoice)}"), "PartiallyPaid", 20000m, 19517m);
    }

    // ---- Concurrency ----------------------------------------------------------------------------------

    [Fact]
    public async Task ConcurrentPaymentsOnOneInvoiceAreSerializedAndNeverOverpayIt()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 1));
        var other = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1));
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);

        // Three payments of 15000 against 39517 owed: two fit, the third would overpay. One of them also
        // pays a second invoice, so locks over several invoices (taken by id) are exercised too.
        var bodies = new object[]
        {
            PaymentBody(setup.CustomerId, "ALL", 15000m, (Id(invoice), 15000m)),
            PaymentBody(setup.CustomerId, "ALL", 15000m, (Id(invoice), 15000m)),
            PaymentBody(setup.CustomerId, "ALL", 19321m, (Id(other), 4321m), (Id(invoice), 15000m)),
        };
        var responses = await RaceInvoiceAsync(Id(invoice), [.. bodies.Select(requestBody => (Func<Task<HttpResponseMessage>>)(() =>
            SendRawAsync(admin, HttpMethod.Post, "/api/payments", requestBody, Guid.NewGuid().ToString(), token)))]);
        try
        {
            Assert.Equal(2, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
            await ProblemDetailsAssert.IsProblemAsync(Assert.Single(responses, response => response.StatusCode != HttpStatusCode.Created), HttpStatusCode.Conflict, "payment_exceeds_outstanding");
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(30000m, await Database.ScalarAsync<decimal>($"SELECT sum(\"Amount\") FROM billing.payment_allocations WHERE \"InvoiceId\" = '{Id(invoice)}' AND \"PaymentStatus\" = 'Active'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments"));
        Assert.Equal(0L, await Database.ScalarAsync<long>(
            """
            SELECT count(*) FROM billing.invoices i
            WHERE i."Total" < (SELECT coalesce(sum(a."Amount"), 0) FROM billing.payment_allocations a WHERE a."InvoiceId" = i."Id" AND a."PaymentStatus" = 'Active')
            """));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments p WHERE p.\"Amount\" <> (SELECT sum(a.\"Amount\") FROM billing.payment_allocations a WHERE a.\"PaymentId\" = p.\"Id\")"));
    }

    // ---- Reversal and the cancellation guard (D013, deferred from T24) -------------------------------------

    [Fact]
    public async Task AnInvoiceWithActivePaymentsCantBeCancelledUntilThePaymentsAreReversed()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var invoice = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(order)));
        var payment = await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 20000m, (Id(invoice), 20000m));

        using (var refused = await SendAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(invoice)}/cancel", new { reason = "Gabim", version = Version(invoice) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, "invoice_has_active_payments");
        }

        Assert.Equal("Issued", await Database.ScalarAsync<string>($"SELECT \"Status\" FROM billing.invoices WHERE \"Id\" = '{Id(invoice)}'"));
        Assert.Equal("Issued", await Database.ScalarAsync<string>($"SELECT \"InvoiceStatus\" FROM billing.invoice_orders WHERE \"InvoiceId\" = '{Id(invoice)}'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.cancelled'"));

        // A reverser without Prices.View: the response carries no amounts.
        await CreateUserAsync("reverser", await CreateRoleAsync("Korrigjues", Permissions.PaymentsReverse));
        var reverser = await SignInAsync("reverser");
        var reversePath = $"/api/payments/{Id(payment)}/reverse";
        var invalid = new (object Body, HttpStatusCode Status, string Code)[]
        {
            (new { reason = "  ", version = Version(payment) }, HttpStatusCode.BadRequest, "validation_failed"),
            (new { reason = "Gabim", version = Version(payment) + 1 }, HttpStatusCode.Conflict, "concurrency_conflict"),
        };
        foreach (var (requestBody, status, code) in invalid)
        {
            using var response = await SendAsync(reverser, HttpMethod.Post, reversePath, requestBody);
            await ProblemDetailsAssert.IsProblemAsync(response, status, code);
        }

        using (var unknown = await SendAsync(reverser, HttpMethod.Post, $"/api/payments/{Guid.NewGuid()}/reverse", new { reason = "Gabim", version = 1u }))
        {
            await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.NotFound, "not_found");
        }

        JsonElement reversed;
        using (var reverse = await SendAsync(reverser, HttpMethod.Post, reversePath, new { reason = "  Pagesa u regjistrua gabim  ", version = Version(payment) }))
        {
            Assert.Equal(HttpStatusCode.OK, reverse.StatusCode);
            var text = await reverse.Content.ReadAsStringAsync();
            AssertContainsNone(text, ["\"amount\"", "20000"]);
            using var document = JsonDocument.Parse(text);
            reversed = document.RootElement.Clone();
        }

        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
        Assert.Equal("Pagesa u regjistrua gabim", reversed.GetProperty("reversalReason").GetString());
        Assert.Equal(1, reversed.GetProperty("allocations").GetArrayLength()); // kept as history

        using (var again = await SendAsync(admin, HttpMethod.Post, reversePath, new { reason = "Përsëri", version = Version(reversed) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(again, HttpStatusCode.Conflict, "payment_transition_not_allowed");
        }

        // The invoice owes everything again, and now it can be cancelled; the reversed allocation stays.
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(invoice)}"), "Unpaid", 0m, CrownAll);
        await CancelInvoiceAsync(admin, await GetJsonAsync(admin, $"/api/invoices/{Id(invoice)}"));
        Assert.Equal("Reversed/Cancelled/20000.00", await Database.ScalarAsync<string>(
            $"SELECT \"PaymentStatus\" || '/' || \"InvoiceStatus\" || '/' || \"Amount\" FROM billing.payment_allocations WHERE \"InvoiceId\" = '{Id(invoice)}'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments"));

        // A cancelled invoice receives no payments; its order can be invoiced again.
        using (var toCancelled = await SendKeyedAsync(admin, HttpMethod.Post, "/api/payments", PaymentBody(setup.CustomerId, "ALL", 1m, (Id(invoice), 1m)), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(toCancelled, HttpStatusCode.Conflict, "payment_invoice_not_payable");
        }

        Assert.Equal(1, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32());

        // Audit: the reversal (no amounts) is visible with Audit.View alone.
        await CreateUserAsync("auditor", await CreateRoleAsync("Auditor", Permissions.AuditView));
        var entry = (await GetJsonAsync(await SignInAsync("auditor"), "/api/audit?action=payment.reversed")).GetProperty("items")[0];
        var changes = entry.GetProperty("changes").GetString()!;
        Assert.Contains("Pagesa u regjistrua gabim", changes, StringComparison.Ordinal);
        Assert.Contains(invoice.GetProperty("number").GetString()!, changes, StringComparison.Ordinal);
        Assert.DoesNotContain("20000", changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APaymentOrReversalRacingACancellationNeverLeavesACancelledInvoiceWithActivePayments()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);

        // Payment against cancellation of the same issued invoice: exactly one succeeds.
        for (var round = 0; round < 3; round++)
        {
            var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1));
            var responses = await RaceInvoiceAsync(
                Id(invoice),
                () => SendRawAsync(admin, HttpMethod.Post, "/api/payments", PaymentBody(setup.CustomerId, "ALL", 4321m, (Id(invoice), 4321m)), Guid.NewGuid().ToString(), token),
                () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(invoice)}/cancel", new { reason = "Korrigjim", version = Version(invoice) }, null, token));
            try
            {
                if (responses[0].StatusCode == HttpStatusCode.Created)
                {
                    await ProblemDetailsAssert.IsProblemAsync(responses[1], HttpStatusCode.Conflict, "invoice_has_active_payments");
                    Assert.Equal("Issued", await Database.ScalarAsync<string>($"SELECT \"Status\" FROM billing.invoices WHERE \"Id\" = '{Id(invoice)}'"));
                }
                else
                {
                    Assert.Equal(HttpStatusCode.OK, responses[1].StatusCode);
                    await ProblemDetailsAssert.IsProblemAsync(responses[0], HttpStatusCode.Conflict, "payment_invoice_not_payable");
                    Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM billing.payment_allocations WHERE \"InvoiceId\" = '{Id(invoice)}'"));
                }
            }
            finally
            {
                DisposeAll(responses);
            }
        }

        // Reversal against cancellation: the cancellation succeeds only if it sees the reversal committed.
        for (var round = 0; round < 3; round++)
        {
            var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1));
            var payment = await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 4321m, (Id(invoice), 4321m));
            var responses = await RaceInvoiceAsync(
                Id(invoice),
                () => SendRawAsync(admin, HttpMethod.Post, $"/api/payments/{Id(payment)}/reverse", new { reason = "Korrigjim", version = Version(payment) }, null, token),
                () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(invoice)}/cancel", new { reason = "Korrigjim", version = Version(invoice) }, null, token));
            try
            {
                Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
                if (responses[1].StatusCode != HttpStatusCode.OK)
                {
                    await ProblemDetailsAssert.IsProblemAsync(responses[1], HttpStatusCode.Conflict, "invoice_has_active_payments");
                }
            }
            finally
            {
                DisposeAll(responses);
            }
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>(
            """
            SELECT count(*) FROM billing.payment_allocations a JOIN billing.invoices i ON i."Id" = a."InvoiceId"
            WHERE a."PaymentStatus" = 'Active' AND i."Status" <> 'Issued'
            """));
        Assert.Equal(0L, await Database.ScalarAsync<long>(
            """
            SELECT count(*) FROM billing.payment_allocations a
            JOIN billing.payments p ON p."Id" = a."PaymentId" JOIN billing.invoices i ON i."Id" = a."InvoiceId"
            WHERE a."PaymentStatus" <> p."Status" OR a."InvoiceStatus" <> i."Status"
            """));
    }

    // ---- Rollback and database guarantees --------------------------------------------------------------

    [Fact]
    public async Task AFailedRecordingOrReversalRollsBackEverything()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var first = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.CrownId, 1));
        var second = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1));
        var key = Guid.NewGuid();
        var body = PaymentBody(setup.CustomerId, "ALL", 43838m, (Id(first), CrownAll), (Id(second), 4321m));

        // A test-only trigger makes the audit insert fail after payment and allocations were written.
        await Database.ExecuteAsync(
            """
            CREATE FUNCTION audit.t26_fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 't26 forced failure'; END $$;
            CREATE TRIGGER t26_fail BEFORE INSERT ON audit.entries FOR EACH ROW WHEN (NEW."Action" LIKE 'payment.%') EXECUTE FUNCTION audit.t26_fail();
            """);
        using (var failed = await SendKeyedAsync(admin, HttpMethod.Post, "/api/payments", body, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(failed, HttpStatusCode.InternalServerError, "internal_error");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payments"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.payment_allocations"));
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(first)}"), "Unpaid", 0m, CrownAll);

        await Database.ExecuteAsync("DROP TRIGGER t26_fail ON audit.entries;");

        // The key wasn't consumed by the failed attempt: the same request now succeeds.
        var payment = await RecordPaymentAsync(admin, body, key);
        AssertPaymentState(await GetJsonAsync(admin, $"/api/invoices/{Id(second)}"), "Paid", 4321m, 0m);

        // A failed reversal changes nothing either.
        await Database.ExecuteAsync("CREATE TRIGGER t26_fail BEFORE INSERT ON audit.entries FOR EACH ROW WHEN (NEW.\"Action\" LIKE 'payment.%') EXECUTE FUNCTION audit.t26_fail();");
        using (var failed = await SendAsync(admin, HttpMethod.Post, $"/api/payments/{Id(payment)}/reverse", new { reason = "Gabim", version = Version(payment) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(failed, HttpStatusCode.InternalServerError, "internal_error");
        }

        await Database.ExecuteAsync("DROP TRIGGER t26_fail ON audit.entries; DROP FUNCTION audit.t26_fail();");
        Assert.Equal("Active,Active", await Database.ScalarAsync<string>("SELECT string_agg(\"PaymentStatus\", ',') FROM billing.payment_allocations"));
        Assert.Equal(Version(payment), Version(await GetJsonAsync(admin, $"/api/payments/{Id(payment)}")));
        await ReversePaymentAsync(admin, payment, "Gabim");
        Assert.Equal("Reversed,Reversed", await Database.ScalarAsync<string>("SELECT string_agg(\"PaymentStatus\", ',') FROM billing.payment_allocations"));
    }

    [Fact]
    public async Task TheDatabaseRefusesOverpaymentCancellationWithActivePaymentsEditsAndDeletes()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var invoice = await IssuedDirectAsync(admin, setup.CustomerId, "ALL", Line(setup.ModelId, 1)); // 4321
        var eurInvoice = await IssuedDirectAsync(admin, setup.CustomerId, "EUR", Line(setup.CrownId, 1));
        var draft = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));
        var payment = await RecordPaymentAsync(admin, setup.CustomerId, "ALL", 4000m, (Id(invoice), 4000m));
        var userId = await Database.ScalarAsync<Guid>("SELECT \"CreatedByUserId\" FROM billing.payments");

        // A second payment row written directly (bypassing the service) to try allocations against.
        var rogue = Guid.NewGuid();
        await Database.ExecuteAsync(
            $"""
            INSERT INTO billing.payments ("Id", "CustomerId", "Currency", "Amount", "Method", "PaymentDate", "Status", "CreatedAt", "CreatedByUserId", "IdempotencyKey", "RequestFingerprint")
            VALUES ('{rogue}', '{setup.CustomerId}', 'ALL', 1000, 'Cash', current_date, 'Active', now(), '{userId}', gen_random_uuid(), repeat('a', 64))
            """);

        string Allocation(Guid invoiceId, string currency, decimal amount, string invoiceStatus = "Issued") =>
            $"""INSERT INTO billing.payment_allocations ("PaymentId", "InvoiceId", "CustomerId", "Currency", "Amount", "PaymentStatus", "InvoiceStatus") VALUES ('{rogue}', '{invoiceId}', '{setup.CustomerId}', '{currency}', {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}, 'Active', '{invoiceStatus}')""";

        var refused = new (string Sql, string State, string? Constraint)[]
        {
            (Allocation(Id(invoice), "ALL", 322m), PostgresErrorCodes.CheckViolation, "ck_payment_allocations_within_invoice_total"), // 4000 + 322 > 4321
            (Allocation(Id(eurInvoice), "ALL", 1m), PostgresErrorCodes.ForeignKeyViolation, null), // currency differs from the invoice
            (Allocation(Id(draft), "ALL", 1m), PostgresErrorCodes.ForeignKeyViolation, null), // the draft's status isn't Issued
            (Allocation(Id(draft), "ALL", 1m, "Draft"), PostgresErrorCodes.CheckViolation, "ck_payment_allocations_active_invoice_issued"),
            ($"UPDATE billing.invoices SET \"Status\" = 'Cancelled' WHERE \"Id\" = '{Id(invoice)}'", PostgresErrorCodes.CheckViolation, "ck_payment_allocations_active_invoice_issued"),
            ("DELETE FROM billing.payment_allocations", PostgresErrorCodes.RestrictViolation, null),
            ("DELETE FROM billing.payments", PostgresErrorCodes.RestrictViolation, null),
            ("UPDATE billing.payment_allocations SET \"Amount\" = 1", PostgresErrorCodes.RestrictViolation, null),
            ($"UPDATE billing.payments SET \"Amount\" = 1 WHERE \"Id\" = '{Id(payment)}'", PostgresErrorCodes.RestrictViolation, null),
            ($"UPDATE billing.payments SET \"Status\" = 'Reversed', \"Amount\" = 1, \"ReversedAt\" = now(), \"ReversedByUserId\" = '{userId}', \"ReversalReason\" = 'x' WHERE \"Id\" = '{Id(payment)}'", PostgresErrorCodes.RestrictViolation, null),
            ($"UPDATE billing.payments SET \"Status\" = 'Reversed' WHERE \"Id\" = '{Id(payment)}'", PostgresErrorCodes.CheckViolation, "ck_payments_reversal_fields"),
        };
        foreach (var (sql, state, constraint) in refused)
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(sql));
            Assert.Equal(state, exception.SqlState);
            if (constraint is not null)
            {
                Assert.Equal(constraint, exception.ConstraintName);
            }
        }

        // A reversal through SQL moves the allocations too (cascade); afterwards it is final.
        await Database.ExecuteAsync($"UPDATE billing.payments SET \"Status\" = 'Reversed', \"ReversedAt\" = now(), \"ReversedByUserId\" = '{userId}', \"ReversalReason\" = 'x' WHERE \"Id\" = '{Id(payment)}'");
        Assert.Equal("Reversed", await Database.ScalarAsync<string>($"SELECT \"PaymentStatus\" FROM billing.payment_allocations WHERE \"PaymentId\" = '{Id(payment)}'"));
        var reactivate = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync($"UPDATE billing.payments SET \"Status\" = 'Active', \"ReversedAt\" = NULL, \"ReversedByUserId\" = NULL, \"ReversalReason\" = NULL WHERE \"Id\" = '{Id(payment)}'"));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, reactivate.SqlState);

        // The raw-SQL keys exist, and the invoice relationship constraints from T23 are untouched.
        foreach (var (name, table, definition) in new[]
        {
            ("FK_payment_allocations_payments_PaymentId_PaymentStatus", "billing.payment_allocations", "FOREIGN KEY (\"PaymentId\", \"PaymentStatus\") REFERENCES billing.payments(\"Id\", \"Status\") ON UPDATE CASCADE ON DELETE RESTRICT"),
            ("FK_payment_allocations_invoices_InvoiceId_InvoiceStatus", "billing.payment_allocations", "FOREIGN KEY (\"InvoiceId\", \"InvoiceStatus\") REFERENCES billing.invoices(\"Id\", \"Status\") ON UPDATE CASCADE ON DELETE RESTRICT"),
            ("AK_payments_Id_Status", "billing.payments", "UNIQUE (\"Id\", \"Status\")"),
            ("AK_invoices_Id_Status", "billing.invoices", "UNIQUE (\"Id\", \"Status\")"),
            ("FK_invoice_orders_invoices_InvoiceId_InvoiceStatus", "billing.invoice_orders", "FOREIGN KEY (\"InvoiceId\", \"InvoiceStatus\") REFERENCES billing.invoices(\"Id\", \"Status\") ON UPDATE CASCADE ON DELETE RESTRICT"),
        })
        {
            Assert.Equal(definition, await Database.ScalarAsync<string>($"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = '{name}' AND conrelid = '{table}'::regclass"));
        }

        Assert.Equal(3L, await Database.ScalarAsync<long>(
            "SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal AND tgname IN ('payments_guard', 'payment_allocations_guard', 'payment_allocations_within_total')"));
    }

    // ---- Helpers --------------------------------------------------------------------------------------

    private sealed record AllocationBody(Guid InvoiceId, decimal Amount);

    private sealed record PaymentRequestBody(Guid CustomerId, string Currency, decimal Amount, string Method, string PaymentDate, string? Reference, string? Notes, AllocationBody[] Allocations);

    private static PaymentRequestBody PaymentBody(Guid customerId, string currency, decimal amount, params (Guid InvoiceId, decimal Amount)[] allocations) =>
        PaymentBody(customerId, currency, amount, allocations, paymentDate: null);

    private static PaymentRequestBody PaymentBody(
        Guid customerId, string currency, decimal amount, (Guid InvoiceId, decimal Amount)[] allocations, string? method = null, string? paymentDate = null, string? reference = null) =>
        new(customerId, currency, amount, method ?? "Cash", paymentDate ?? Today, reference, null, [.. allocations.Select(allocation => new AllocationBody(allocation.InvoiceId, allocation.Amount))]);

    private static Task<JsonElement> RecordPaymentAsync(HttpClient client, Guid customerId, string currency, decimal amount, params (Guid InvoiceId, decimal Amount)[] allocations) =>
        RecordPaymentAsync(client, PaymentBody(customerId, currency, amount, allocations), Guid.NewGuid());

    private static Task<JsonElement> RecordPaymentAsync(
        HttpClient client, Guid customerId, string currency, decimal amount, (Guid InvoiceId, decimal Amount)[] allocations, string method, string paymentDate, string reference) =>
        RecordPaymentAsync(client, PaymentBody(customerId, currency, amount, allocations, method, paymentDate, reference), Guid.NewGuid());

    private static async Task<JsonElement> RecordPaymentAsync(HttpClient client, PaymentRequestBody body, Guid key)
    {
        using var response = await SendKeyedAsync(client, HttpMethod.Post, "/api/payments", body, key);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<JsonElement> ReversePaymentAsync(HttpClient client, JsonElement payment, string reason)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/payments/{Id(payment)}/reverse", new { reason, version = Version(payment) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reversed = await JsonAsync(response);
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
        return reversed;
    }

    private static async Task<JsonElement> IssuedDirectAsync(HttpClient client, Guid customerId, string currency, params object[] items) =>
        await IssueAsync(client, await CreateDirectAsync(client, Direct(customerId, items) with { Currency = currency }));

    /// <summary>
    /// The invoice as stored: its complete JSON without the derived payment state (T26), which only
    /// <c>GET /api/invoices/{id}</c> carries (not mutation responses). The state is asserted first, so "the
    /// invoice is unchanged" stays an exact comparison of every stored field.
    /// </summary>
    private static string StoredInvoice(JsonElement invoice, string? paymentStatus)
    {
        var node = JsonNode.Parse(invoice.GetRawText())!.AsObject();
        if (paymentStatus is null)
        {
            Assert.False(node.ContainsKey("payment"));
        }
        else
        {
            Assert.Equal(paymentStatus, invoice.GetProperty("payment").GetProperty("status").GetString());
            Assert.True(node.Remove("payment"));
        }

        return node.ToJsonString();
    }

    private static void AssertPaymentState(JsonElement invoice, string status, decimal paid, decimal outstanding)
    {
        var payment = invoice.GetProperty("payment");
        Assert.Equal(status, payment.GetProperty("status").GetString());
        Assert.Equal(paid, payment.GetProperty("paidAmount").GetDecimal());
        Assert.Equal(outstanding, payment.GetProperty("outstandingAmount").GetDecimal());
    }

    private static void AssertBalance(JsonElement balance, string currency, string invoiced, string paid, string outstanding, int issued, int open)
    {
        Assert.Equal(currency, balance.GetProperty("currency").GetString());
        Assert.Equal(invoiced, balance.GetProperty("invoicedAmount").GetRawText());
        Assert.Equal(paid, balance.GetProperty("paidAmount").GetRawText());
        Assert.Equal(outstanding, balance.GetProperty("outstandingAmount").GetRawText());
        Assert.Equal(issued, balance.GetProperty("issuedInvoiceCount").GetInt32());
        Assert.Equal(open, balance.GetProperty("openInvoiceCount").GetInt32());
    }
}
