using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DentalLab.Application.Documents;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Invoice cancellation and PDF download (T24) through the real API and PostgreSQL: draft and issued
/// cancellation, atomic release of the order links, restored order rules, re-invoicing, concurrency,
/// the original PDF (download, pending recovery, preservation), database constraints, audit and privacy.
/// </summary>
public sealed partial class InvoiceTests
{
    // ---- Draft cancellation ----------------------------------------------------------------------------

    [Fact]
    public async Task ACancelledDraftKeepsItsContentGetsNoNumberOrPdfAndIsReadOnly()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var orderDraft = await CreateFromOrdersAsync(admin, Id(order));
        var direct = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 2)) with { PatientReference = PatientMarker });

        foreach (var draft in new[] { orderDraft, direct })
        {
            var cancelled = await CancelInvoiceAsync(admin, draft, "  Nuk duhet  ");
            Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("number").ValueKind);
            Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("issueDate").ValueKind);
            Assert.Equal(draft.GetProperty("items").GetRawText(), cancelled.GetProperty("items").GetRawText());
            Assert.Equal(draft.GetProperty("orders").GetRawText(), cancelled.GetProperty("orders").GetRawText());
            Assert.Equal(draft.GetProperty("total").GetDecimal(), cancelled.GetProperty("total").GetDecimal());

            // Read-only: no edit, issue, second cancellation or PDF.
            var version = Version(cancelled);
            var rejected = new (HttpMethod Method, string Path, object Body, string Code)[]
            {
                (HttpMethod.Put, $"/api/invoices/{Id(draft)}", new { notes = "x", version }, "invoice_not_editable"),
                (HttpMethod.Put, $"/api/invoices/{Id(draft)}/items", new { items = new[] { Line(setup.ModelId, 1) }, version }, "invoice_not_editable"),
                (HttpMethod.Put, $"/api/invoices/{Id(draft)}/orders", new { orderIds = new[] { Id(order) }, version }, "invoice_not_editable"),
                (HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version }, "invoice_transition_not_allowed"),
                (HttpMethod.Post, $"/api/invoices/{Id(draft)}/cancel", new { reason = "Përsëri", version }, "invoice_transition_not_allowed"),
            };
            foreach (var (method, path, body, code) in rejected)
            {
                using var response = await SendKeyedAsync(admin, method, path, body, Guid.NewGuid());
                await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, code);
            }

            using var pdf = await GetAsync(admin, $"/api/invoices/{Id(draft)}/pdf");
            await ProblemDetailsAssert.IsProblemAsync(pdf, HttpStatusCode.Conflict, "invoice_not_issued");
            Assert.Equal(cancelled.GetRawText(), (await GetJsonAsync(admin, $"/api/invoices/{Id(draft)}")).GetRawText());
        }

        // No number, no PDF; the draft's link is kept as history (Cancelled) and the order never was reserved.
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal("Cancelled", await Database.ScalarAsync<string>($"SELECT \"InvoiceStatus\" FROM billing.invoice_orders WHERE \"InvoiceId\" = '{Id(orderDraft)}'"));
        Assert.Equal(1, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32());
        Assert.Equal(R, await Database.ScalarAsync<string>($"SELECT \"Status\" FROM orders.orders WHERE \"Id\" = '{Id(order)}'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>(
            """SELECT count(*) FROM audit.entries WHERE "Action" = 'invoice.cancelled' AND "Changes"->>'reason' = 'Nuk duhet' AND "Changes"->'status'->>'from' = 'Draft' AND "Changes"->'status'->>'to' = 'Cancelled'"""));
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{PatientMarker}%'"));
    }

    // ---- Issued cancellation, release and re-invoicing ---------------------------------------------------

    [Fact]
    public async Task CancellingAnIssuedConsolidatedInvoiceReleasesItsOrdersAtomicallyAndKeepsEverythingElse()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var ready = await DriveAsync(admin, await CreateOrderAsync(admin, setup.CustomerId, "ALL", PatientMarker, Line(setup.CrownId, 2)), R);
        var delivered = await DriveAsync(admin, await CreateOrderAsync(admin, setup.CustomerId, "ALL", SecondPatientMarker, Line(setup.ModelId, 1)), D);
        var issued = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(ready), Id(delivered)));
        var number = issued.GetProperty("number").GetString()!;
        var pdfRow = await Database.ScalarAsync<string>("SELECT row(\"Id\", \"StoredName\", \"Sha256\", \"SizeBytes\", \"Snapshot\", \"DocumentNumber\")::text FROM documents.document_pdfs");
        var file = Assert.Single(Directory.GetFiles(DocumentsFolder));
        var original = await File.ReadAllBytesAsync(file);
        var readyBefore = StoredOrder(await GetJsonAsync(admin, $"/api/orders/{Id(ready)}"), invoiced: true);
        var deliveredBefore = StoredOrder(await GetJsonAsync(admin, $"/api/orders/{Id(delivered)}"), invoiced: true);

        // A canceller with Invoices.Cancel only (no Prices.View): the response carries no amounts.
        await CreateUserAsync("canceller", await CreateRoleAsync("Anulues", Permissions.InvoicesCancel));
        var canceller = await SignInAsync("canceller");
        using var cancel = await SendAsync(canceller, HttpMethod.Post, $"/api/invoices/{Id(issued)}/cancel", new { reason = "Klienti kërkoi korrigjim", version = Version(issued) });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var text = await cancel.Content.ReadAsStringAsync();
        Assert.DoesNotContain("\"prices\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"total\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("83355", text, StringComparison.Ordinal);

        // Number, issue date, lines, totals, PDF reference and links are kept; only the status changed.
        var cancelled = await GetJsonAsync(admin, $"/api/invoices/{Id(issued)}");
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal(number, cancelled.GetProperty("number").GetString());
        Assert.Equal(issued.GetProperty("issueDate").GetString(), cancelled.GetProperty("issueDate").GetString());
        Assert.Equal(issued.GetProperty("issuedAt").GetString(), cancelled.GetProperty("issuedAt").GetString());
        Assert.Equal(issued.GetProperty("items").GetRawText(), cancelled.GetProperty("items").GetRawText());
        Assert.Equal(issued.GetProperty("orders").GetRawText(), cancelled.GetProperty("orders").GetRawText());
        Assert.Equal(83355m, cancelled.GetProperty("total").GetDecimal());
        Assert.Equal(pdfRow, await Database.ScalarAsync<string>("SELECT row(\"Id\", \"StoredName\", \"Sha256\", \"SizeBytes\", \"Snapshot\", \"DocumentNumber\")::text FROM documents.document_pdfs"));
        Assert.Equal(await Database.ScalarAsync<Guid>("SELECT \"Id\" FROM documents.document_pdfs"), await Database.ScalarAsync<Guid>($"SELECT \"PdfId\" FROM billing.invoices WHERE \"Id\" = '{Id(issued)}'"));
        Assert.Equal(original, await File.ReadAllBytesAsync(file));

        // Every link released in the same commit and kept as history; the orders themselves are untouched.
        Assert.Equal("Cancelled,Cancelled", await Database.ScalarAsync<string>($"SELECT string_agg(\"InvoiceStatus\", ',') FROM billing.invoice_orders WHERE \"InvoiceId\" = '{Id(issued)}'"));
        Assert.Equal(readyBefore, StoredOrder(await GetJsonAsync(admin, $"/api/orders/{Id(ready)}"), invoiced: false));
        Assert.Equal(deliveredBefore, StoredOrder(await GetJsonAsync(admin, $"/api/orders/{Id(delivered)}"), invoiced: false));
        Assert.Equal(2, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32());
        Assert.Equal(1, (await GetJsonAsync(admin, $"/api/invoices?orderId={Id(ready)}&status=Cancelled")).GetProperty("totalCount").GetInt32());

        // The cancelled invoice's original PDF is still downloadable, byte for byte, after later changes.
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"Name\" = 'Emër i Ri' WHERE \"Id\" = '{setup.CustomerId}'");
        await SetStandardPricesAsync(admin, setup.CrownId, all: 99000, eur: 300);
        await Database.ExecuteAsync("UPDATE settings.laboratory_settings SET \"Name\" = 'Laborator Tjetër', \"PrintPatientReferenceOnInvoices\" = false");
        var downloaded = await DownloadPdfAsync(admin, Id(issued), number);
        Assert.Equal(original, downloaded);
        Assert.Equal(await Database.ScalarAsync<string>("SELECT \"Sha256\" FROM documents.document_pdfs"), Convert.ToHexStringLower(SHA256.HashData(downloaded)));

        // Re-invoicing: a new invoice for the same orders gets a new number; the old one is never reused.
        var reissued = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(ready), Id(delivered)));
        Assert.Equal($"INV-{Year}-00002", reissued.GetProperty("number").GetString());
        Assert.Equal(number, (await GetJsonAsync(admin, $"/api/invoices/{Id(issued)}")).GetProperty("number").GetString());
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM billing.invoices WHERE \"Number\" = '{number}'"));
        Assert.Equal(83355m, reissued.GetProperty("total").GetDecimal()); // copied from the order snapshots, not from today's catalog
        Assert.Equal(2, (await GetJsonAsync(admin, $"/api/invoices?orderId={Id(ready)}")).GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32());

        // One transactional audit entry with reason, number and the released orders; no amounts, patients or paths.
        var audit = await Database.ScalarAsync<string>("SELECT \"Changes\"::text FROM audit.entries WHERE \"Action\" = 'invoice.cancelled'");
        using (var changes = JsonDocument.Parse(audit!))
        {
            Assert.Equal(number, changes.RootElement.GetProperty("number").GetString());
            Assert.Equal("Issued", changes.RootElement.GetProperty("status").GetProperty("from").GetString());
            Assert.Equal("Klienti kërkoi korrigjim", changes.RootElement.GetProperty("reason").GetString());
            Assert.Equal(2, changes.RootElement.GetProperty("releasedOrderCount").GetInt32());
            Assert.Equal($"{ready.GetProperty("number").GetString()}, {delivered.GetProperty("number").GetString()}", changes.RootElement.GetProperty("orderNumbers").GetString());
            Assert.False(changes.RootElement.TryGetProperty("total", out _));
        }

        var storedName = await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs WHERE \"DocumentNumber\" = '" + number + "'");
        foreach (var secret in new[] { PatientMarker, SecondPatientMarker, storedName!, DataRoot })
        {
            Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE strpos(\"Changes\"::text, '{secret.Replace("'", "''", StringComparison.Ordinal)}') > 0"));
            foreach (var logEvent in Factory.Logs.Events)
            {
                Assert.DoesNotContain(secret, logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
                Assert.DoesNotContain(secret, logEvent.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
            }
        }

        // Audit.View alone sees the whole entry (it carries no amounts).
        await CreateUserAsync("auditor", await CreateRoleAsync("Auditor", Permissions.AuditView));
        var auditor = await SignInAsync("auditor");
        var entry = (await GetJsonAsync(auditor, "/api/audit?action=invoice.cancelled")).GetProperty("items")[0];
        Assert.Contains("Klienti kërkoi korrigjim", entry.GetProperty("changes").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterARealCancellationTheNormalOrderRulesReturnAndCancellationChangesNoOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var rework = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var cancelOrder = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 1));
        var invoice = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(rework), Id(cancelOrder)));
        rework = await GetJsonAsync(admin, $"/api/orders/{Id(rework)}");
        cancelOrder = await GetJsonAsync(admin, $"/api/orders/{Id(cancelOrder)}");

        using (var blocked = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(rework)}/status", new { status = IP, version = Version(rework) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(blocked, HttpStatusCode.Conflict, "order_invoiced");
        }

        await CancelInvoiceAsync(admin, invoice);
        Assert.Equal(StoredOrder(rework, invoiced: true), StoredOrder(await GetJsonAsync(admin, $"/api/orders/{Id(rework)}"), invoiced: false)); // status, lines and version unchanged

        Assert.Equal(IP, (await ChangeStatusAsync(admin, rework, IP)).GetProperty("status").GetString()); // rework
        using var cancelled = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(cancelOrder)}/cancel", new { reason = "Klienti e anuloi", version = Version(cancelOrder) });
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal("Cancelled", (await JsonAsync(cancelled)).GetProperty("status").GetString());
    }

    // ---- API contract, permissions and validation ---------------------------------------------------------

    [Fact]
    public async Task CancellationNeedsItsPermissionAReasonAndTheCurrentVersionAndRejectionsAuditNothing()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(admin, await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1))));
        var path = $"/api/invoices/{Id(issued)}/cancel";
        await CreateUserAsync("creator", await CreateRoleAsync("Krijues", Permissions.InvoicesView, Permissions.InvoicesCreate, Permissions.PricesView, Permissions.OrdersView));
        var creator = await SignInAsync("creator");

        using (var anonymous = await SendAsync(NewClient(), HttpMethod.Post, path, new { reason = "x", version = Version(issued) }))
        {
            Assert.True(anonymous.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest, anonymous.StatusCode.ToString());
        }

        var rejected = new (HttpClient Client, string Path, object Body, HttpStatusCode Status, string Code)[]
        {
            (creator, path, new { reason = "Gabim", version = Version(issued) }, HttpStatusCode.Forbidden, "forbidden"),
            (admin, path, new { reason = "   ", version = Version(issued) }, HttpStatusCode.BadRequest, "validation_failed"),
            (admin, path, new { reason = new string('r', 501), version = Version(issued) }, HttpStatusCode.BadRequest, "validation_failed"),
            (admin, path, new { reason = "Gabim", version = Version(issued) + 1 }, HttpStatusCode.Conflict, "concurrency_conflict"),
            (admin, $"/api/invoices/{Guid.NewGuid()}/cancel", new { reason = "Gabim", version = 1u }, HttpStatusCode.NotFound, "not_found"),
        };
        foreach (var (client, target, body, status, code) in rejected)
        {
            using var response = await SendAsync(client, HttpMethod.Post, target, body);
            await ProblemDetailsAssert.IsProblemAsync(response, status, code);
        }

        Assert.Equal("Issued", await Database.ScalarAsync<string>($"SELECT \"Status\" FROM billing.invoices WHERE \"Id\" = '{Id(issued)}'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.cancelled'"));

        var cancelled = await CancelInvoiceAsync(admin, issued);
        Assert.Equal(issued.GetProperty("number").GetString(), cancelled.GetProperty("number").GetString());
        Assert.Equal(39517m, cancelled.GetProperty("total").GetDecimal()); // amounts with Prices.View
        using (var again = await SendAsync(admin, HttpMethod.Post, path, new { reason = "Përsëri", version = Version(cancelled) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(again, HttpStatusCode.Conflict, "invoice_transition_not_allowed");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.cancelled'"));
    }

    [Fact]
    public async Task AFailedCancellationRollsBackWithoutReleasingAnyOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var first = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var second = await OrderInAsync(admin, setup.CustomerId, D, Line(setup.ModelId, 1));
        var issued = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(first), Id(second)));

        // A test-only trigger makes the cancellation's audit insert fail after the status update in the same transaction.
        await Database.ExecuteAsync(
            """
            CREATE FUNCTION audit.t24_fail_cancel() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 't24 forced failure'; END $$;
            CREATE TRIGGER t24_fail_cancel BEFORE INSERT ON audit.entries FOR EACH ROW WHEN (NEW."Action" = 'invoice.cancelled') EXECUTE FUNCTION audit.t24_fail_cancel();
            """);
        using (var failed = await SendAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(issued)}/cancel", new { reason = "Gabim", version = Version(issued) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(failed, HttpStatusCode.InternalServerError, "internal_error");
        }

        Assert.Equal("Issued", await Database.ScalarAsync<string>($"SELECT \"Status\" FROM billing.invoices WHERE \"Id\" = '{Id(issued)}'"));
        Assert.Equal("Issued,Issued", await Database.ScalarAsync<string>($"SELECT string_agg(\"InvoiceStatus\", ',') FROM billing.invoice_orders WHERE \"InvoiceId\" = '{Id(issued)}'"));
        Assert.Equal(StoredInvoice(issued, paymentStatus: null), StoredInvoice(await GetJsonAsync(admin, $"/api/invoices/{Id(issued)}"), "Unpaid"));
        Assert.Equal(0, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32());

        await Database.ExecuteAsync("DROP TRIGGER t24_fail_cancel ON audit.entries; DROP FUNCTION audit.t24_fail_cancel();");
        await CancelInvoiceAsync(admin, issued);
        Assert.Equal(2, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32());
    }

    // ---- Concurrency --------------------------------------------------------------------------------------

    [Fact]
    public async Task ConcurrentCancellationsAndCancellationAgainstIssuanceOfTheSameInvoiceEndInOneState()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);

        // Five cancellations of one issued invoice with the same version: exactly one succeeds.
        var issued = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1)))));
        var responses = await RaceInvoiceAsync(Id(issued), [.. Enumerable.Range(0, 5).Select(index => (Func<Task<HttpResponseMessage>>)(() =>
            SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(issued)}/cancel", new { reason = "Gabim " + index, version = Version(issued) }, null, token)))]);
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            foreach (var loser in responses.Where(response => response.StatusCode != HttpStatusCode.OK))
            {
                await ProblemDetailsAssert.IsProblemAsync(loser, HttpStatusCode.Conflict, "concurrency_conflict");
            }
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.cancelled'"));

        // Cancelling a draft while it is being issued (same version): exactly one wins, the state matches it.
        var draft = await CreateFromOrdersAsync(admin, Id(await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 1))));
        responses = await RaceInvoiceAsync(
            Id(draft),
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version = Version(draft) }, Guid.NewGuid().ToString(), token),
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(draft)}/cancel", new { reason = "Nuk duhet", version = Version(draft) }, null, token));
        try
        {
            var winner = Assert.Single(Enumerable.Range(0, 2), index => responses[index].StatusCode == HttpStatusCode.OK);
            await ProblemDetailsAssert.IsProblemAsync(responses[1 - winner], HttpStatusCode.Conflict, "concurrency_conflict");
            var state = await Database.ScalarAsync<string>($"SELECT \"Status\" || '/' || coalesce(\"Number\", '-') FROM billing.invoices WHERE \"Id\" = '{Id(draft)}'");
            Assert.Equal(winner == 0 ? $"Issued/INV-{Year}-00002" : "Cancelled/-", state);
            Assert.Equal(winner == 0 ? 2L : 1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
            Assert.Equal(winner == 0 ? 2L : 1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        }
        finally
        {
            DisposeAll(responses);
        }
    }

    [Fact]
    public async Task CancellationRacingAnOverlappingIssuanceOrAnOrderChangeKeepsOneActiveInvoicePerOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        var first = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var shared = await OrderInAsync(admin, setup.CustomerId, D, Line(setup.ModelId, 1));
        var third = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 2));

        // A grouped invoice is cancelled while an overlapping grouped draft is issued.
        var overlapping = await CreateFromOrdersAsync(admin, Id(shared), Id(third));
        var active = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(first), Id(shared)));
        var responses = await RaceAsync(
            [Id(first), Id(shared), Id(third)],
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(active)}/cancel", new { reason = "Korrigjim", version = Version(active) }, null, token),
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(overlapping)}/issue", new { version = Version(overlapping) }, Guid.NewGuid().ToString(), token));
        try
        {
            Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
            if (responses[1].StatusCode != HttpStatusCode.OK)
            {
                await ProblemDetailsAssert.IsProblemAsync(responses[1], HttpStatusCode.Conflict, "invoice_order_already_invoiced");
            }
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM (SELECT \"OrderId\" FROM billing.invoice_orders WHERE \"InvoiceStatus\" = 'Issued' GROUP BY \"OrderId\" HAVING count(*) > 1) duplicates"));
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM billing.invoice_orders WHERE \"InvoiceId\" = '{Id(active)}' AND \"InvoiceStatus\" <> 'Cancelled'"));

        // A rework racing the cancellation of the order's invoice: refused while the invoice is active, allowed after.
        var reworkOrder = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 3));
        var reworkInvoice = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(reworkOrder)));
        var both = await Task.WhenAll(
            SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(reworkInvoice)}/cancel", new { reason = "Korrigjim", version = Version(reworkInvoice) }, null, token),
            SendRawAsync(admin, HttpMethod.Post, $"/api/orders/{Id(reworkOrder)}/status", new { status = IP, version = Version(reworkOrder) }, null, token));
        try
        {
            Assert.Equal(HttpStatusCode.OK, both[0].StatusCode);
            if (both[1].StatusCode != HttpStatusCode.OK)
            {
                await ProblemDetailsAssert.IsProblemAsync(both[1], HttpStatusCode.Conflict, "order_invoiced");
            }
        }
        finally
        {
            DisposeAll(both);
        }

        // Never an order outside Ready/Delivered on an active issued invoice.
        Assert.Equal(0L, await Database.ScalarAsync<long>(
            """
            SELECT count(*) FROM billing.invoice_orders l JOIN orders.orders o ON o."Id" = l."OrderId"
            WHERE l."InvoiceStatus" = 'Issued' AND o."Status" NOT IN ('Ready', 'Delivered')
            """));
        var reworked = await GetJsonAsync(admin, $"/api/orders/{Id(reworkOrder)}");
        if (reworked.GetProperty("status").GetString() == R)
        {
            Assert.Equal(IP, (await ChangeStatusAsync(admin, reworked, IP)).GetProperty("status").GetString());
        }
    }

    // ---- PDF download -------------------------------------------------------------------------------------

    [Fact]
    public async Task TheOriginalPdfIsDownloadedOnlyWithInvoicesViewAndPricesViewWithSafeHeaders()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(admin, await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1))));
        var draft = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));
        await CreateUserAsync("noPrices", await CreateRoleAsync("Pa çmime", Permissions.InvoicesView));
        await CreateUserAsync("noInvoices", await CreateRoleAsync("Pa fatura", Permissions.PricesView, Permissions.OrdersView));
        await CreateUserAsync("reader", await CreateRoleAsync("Lexues", Permissions.InvoicesView, Permissions.PricesView));
        var path = $"/api/invoices/{Id(issued)}/pdf";

        foreach (var client in new[] { await SignInAsync("noPrices"), await SignInAsync("noInvoices") })
        {
            using var forbidden = await GetAsync(client, path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        using (var anonymous = await GetAsync(NewClient(), path))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var notIssued = await GetAsync(admin, $"/api/invoices/{Id(draft)}/pdf"))
        {
            await ProblemDetailsAssert.IsProblemAsync(notIssued, HttpStatusCode.Conflict, "invoice_not_issued");
        }

        using (var unknown = await GetAsync(admin, $"/api/invoices/{Guid.NewGuid()}/pdf"))
        {
            await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.NotFound, "not_found");
        }

        var reader = await SignInAsync("reader");
        var bytes = await DownloadPdfAsync(reader, Id(issued), issued.GetProperty("number").GetString()!);
        Assert.Equal(await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder))), bytes);
        Assert.Contains("Dokument jofiskal", Documents.PdfTestData.AllText(bytes), StringComparison.Ordinal);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" LIKE '%pdf%' OR \"Action\" LIKE '%download%'")); // downloads aren't audited
    }

    [Fact]
    public async Task APendingPdfIsGeneratedOnDemandFromTheIssuanceSnapshotAlsoAfterCancellation()
    {
        await CreateAdministratorAsync("admin");
        var failing = new FailingRenderer(failures: 2);
        using var factory = new TestApiFactory(Database.ConnectionString, DataRoot, configureServices: services => services.AddSingleton<IPdfRenderer>(failing));
        using var admin = factory.CreateHttpsClient();
        using (var login = await IdentityTestData.LoginAsync(admin, "admin", Password))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        }

        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1))))); // render failure 1
        var number = issued.GetProperty("number").GetString()!;
        var snapshot = await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs");

        // On-demand generation fails again: 503 with Retry-After, the invoice is untouched.
        using (var unavailable = await GetAsync(admin, $"/api/invoices/{Id(issued)}/pdf"))
        {
            await ProblemDetailsAssert.IsProblemAsync(unavailable, HttpStatusCode.ServiceUnavailable, "document_pdf_unavailable");
            Assert.Equal(TimeSpan.FromSeconds(30), unavailable.Headers.RetryAfter?.Delta);
        }

        // Cancelling while the PDF is pending is allowed; it neither renders nor changes the snapshot.
        var cancelled = await CancelInvoiceAsync(admin, await GetJsonFromAsync(admin, $"/api/invoices/{Id(issued)}"));
        Assert.Null(await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs"));

        // Another worker holds the generation claim: the download doesn't render twice and answers 503.
        await Database.ExecuteAsync("UPDATE documents.document_pdfs SET \"ClaimToken\" = gen_random_uuid(), \"ClaimedUntil\" = now() + interval '1 hour'");
        using (var claimed = await GetAsync(admin, $"/api/invoices/{Id(issued)}/pdf"))
        {
            await ProblemDetailsAssert.IsProblemAsync(claimed, HttpStatusCode.ServiceUnavailable, "document_pdf_unavailable");
        }

        // The claim expires: the original document is generated from the issuance snapshot (old number, old laboratory).
        await Database.ExecuteAsync("UPDATE settings.laboratory_settings SET \"Name\" = 'Laborator Tjetër'");
        await Database.ExecuteAsync("UPDATE documents.document_pdfs SET \"ClaimedUntil\" = now() - interval '1 second'");
        var bytes = await DownloadPdfAsync(admin, Id(issued), number);
        var text = Documents.PdfTestData.AllText(bytes);
        Assert.Contains(number, text, StringComparison.Ordinal);
        Assert.Contains("Laboratori Testues", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Laborator Tjetër", text, StringComparison.Ordinal);
        Assert.Equal(snapshot, await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal("Cancelled", (await GetJsonFromAsync(admin, $"/api/invoices/{Id(issued)}")).GetProperty("status").GetString());
        Assert.Equal(Version(cancelled), Version(await GetJsonFromAsync(admin, $"/api/invoices/{Id(issued)}"))); // generation never touches the invoice
        Assert.Equal(bytes, await DownloadPdfAsync(admin, Id(issued), number)); // published once, served unchanged
    }

    // ---- Database constraints -----------------------------------------------------------------------------

    [Fact]
    public async Task TheRawSqlInvoiceConstraintsSurviveTheFullMigrationChain()
    {
        // These guarantees are created by raw SQL in 20261218062709_AddInvoices and are not part of the EF model:
        // a later migration that dropped or changed them would fail here.
        Assert.Equal("u", await Database.ScalarAsync<string>(
            """SELECT contype::text FROM pg_constraint WHERE conname = 'AK_invoices_Id_Status' AND conrelid = 'billing.invoices'::regclass"""));
        Assert.Equal("f/c/r/billing.invoices", await Database.ScalarAsync<string>(
            """
            SELECT contype::text || '/' || confupdtype::text || '/' || confdeltype::text || '/' || confrelid::regclass::text
            FROM pg_constraint WHERE conname = 'FK_invoice_orders_invoices_InvoiceId_InvoiceStatus' AND conrelid = 'billing.invoice_orders'::regclass
            """));
        Assert.Equal("FOREIGN KEY (\"InvoiceId\", \"InvoiceStatus\") REFERENCES billing.invoices(\"Id\", \"Status\") ON UPDATE CASCADE ON DELETE RESTRICT", await Database.ScalarAsync<string>(
            """SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'FK_invoice_orders_invoices_InvoiceId_InvoiceStatus'"""));
        var index = await Database.ScalarAsync<string>("SELECT indexdef FROM pg_indexes WHERE schemaname = 'billing' AND indexname = 'IX_invoice_orders_OrderId_active'");
        Assert.Contains("CREATE UNIQUE INDEX", index!, StringComparison.Ordinal);
        Assert.Contains("(\"OrderId\") WHERE", index!, StringComparison.Ordinal);
        Assert.Contains("\"InvoiceStatus\"", index!, StringComparison.Ordinal);
        Assert.Contains("'Issued'", index!, StringComparison.Ordinal);

        // EF-modelled history keys: links → orders (customer and currency), invoices → PDF (id, document, number).
        Assert.Equal(1L, await Database.ScalarAsync<long>(
            """SELECT count(*) FROM pg_constraint WHERE contype = 'f' AND conrelid = 'billing.invoice_orders'::regclass AND confrelid = 'orders.orders'::regclass AND array_length(conkey, 1) = 3"""));
        Assert.Equal(1L, await Database.ScalarAsync<long>(
            """SELECT count(*) FROM pg_constraint WHERE contype = 'f' AND conrelid = 'billing.invoices'::regclass AND confrelid = 'documents.document_pdfs'::regclass AND array_length(conkey, 1) = 3"""));
    }

    // ---- Helpers ------------------------------------------------------------------------------------------

    /// <summary>Downloads the invoice PDF, asserting the safe download headers; returns the bytes.</summary>
    private static async Task<byte[]> DownloadPdfAsync(HttpClient client, Guid invoiceId, string number)
    {
        using var response = await GetAsync(client, $"/api/invoices/{invoiceId}/pdf");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(number + ".pdf", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        return await response.Content.ReadAsByteArrayAsync();
    }

    private static async Task<JsonElement> GetJsonFromAsync(HttpClient client, string path)
    {
        using var response = await GetAsync(client, path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>Holds the invoice row locked while the requests start, so each one waits for it; then releases it.</summary>
    private async Task<HttpResponseMessage[]> RaceInvoiceAsync(Guid invoiceId, params Func<Task<HttpResponseMessage>>[] requests)
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        Task<HttpResponseMessage[]> all;
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using (var command = new NpgsqlCommand($"SELECT 1 FROM billing.invoices WHERE \"Id\" = '{invoiceId}' FOR UPDATE", connection, transaction))
            {
                await command.ExecuteScalarAsync();
            }

            all = Task.WhenAll(requests.Select(request => request()));
            await WaitForLockWaitsAsync(requests.Length);
            await transaction.RollbackAsync();
        }

        return await all;
    }
}
