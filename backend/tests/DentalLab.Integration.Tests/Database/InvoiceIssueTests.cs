using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DentalLab.Application.Documents;
using DentalLab.Application.Identity;
using DentalLab.Domain.Documents;
using DentalLab.Infrastructure.Documents;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>Invoice issuance (T23): numbering, revalidation, active order links, idempotency, concurrency, PDF, integrity and privacy.</summary>
public sealed partial class InvoiceTests
{
    private static readonly int[] CrownTeeth = [11, 21];

    // ---- Issuance ------------------------------------------------------------------------------------------

    [Fact]
    public async Task IssuingAConsolidatedInvoiceNumbersLinksSnapshotsAuditsAndRendersThePdfAfterTheCommit()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var ready = await DriveAsync(admin, await CreateOrderAsync(admin, setup.CustomerId, "ALL", PatientMarker, Line(setup.CrownId, 2)), R);
        var delivered = await DriveAsync(admin, await CreateOrderAsync(admin, setup.CustomerId, "ALL", SecondPatientMarker, Line(setup.ModelId, 1)), D);
        var draft = await CreateFromOrdersAsync(admin, Id(ready), Id(delivered));

        var issued = await IssueAsync(admin, draft);
        var number = $"INV-{Year}-00001";
        Assert.Equal("Issued", issued.GetProperty("status").GetString());
        Assert.Equal(number, issued.GetProperty("number").GetString());
        Assert.Equal(Today, issued.GetProperty("issueDate").GetString());
        Assert.NotEqual(JsonValueKind.Null, issued.GetProperty("issuedAt").ValueKind);
        Assert.Equal(83355m, issued.GetProperty("total").GetDecimal());
        Assert.Equal(draft.GetProperty("items").GetRawText(), issued.GetProperty("items").GetRawText());

        // Orders keep their status; their links are active.
        Assert.Equal(R, (await GetJsonAsync(admin, $"/api/orders/{Id(ready)}")).GetProperty("status").GetString());
        Assert.Equal(D, (await GetJsonAsync(admin, $"/api/orders/{Id(delivered)}")).GetProperty("status").GetString());
        Assert.Equal(2L, await Database.ScalarAsync<long>($"SELECT count(*) FROM billing.invoice_orders WHERE \"InvoiceId\" = '{Id(issued)}' AND \"InvoiceStatus\" = 'Issued'"));

        // Invoice, PDF row and audit entry committed together; the PDF file was generated after the commit.
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM documents.document_pdfs WHERE \"DocumentType\" = 'INV' AND \"DocumentId\" = '{Id(issued)}' AND \"DocumentNumber\" = '{number}'"));
        Assert.Equal(await Database.ScalarAsync<Guid>("SELECT \"Id\" FROM documents.document_pdfs"), await Database.ScalarAsync<Guid>("SELECT \"PdfId\" FROM billing.invoices"));
        var storedName = await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs");
        Assert.NotNull(storedName);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(DocumentsFolder, storedName!));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), await Database.ScalarAsync<string>("SELECT \"Sha256\" FROM documents.document_pdfs"));
        var text = Documents.PdfTestData.AllText(bytes);
        Assert.Contains(number, text, StringComparison.Ordinal);
        Assert.Contains("FATUR", text.ToUpperInvariant(), StringComparison.Ordinal);
        Assert.Contains($"ORD-{Year}-00001", text, StringComparison.Ordinal);
        Assert.Contains($"ORD-{Year}-00002", text, StringComparison.Ordinal);
        Assert.Contains(PatientMarker, text, StringComparison.Ordinal);
        Assert.Contains(SecondPatientMarker, text, StringComparison.Ordinal);
        Assert.Contains("Totali (ALL) 83 355 ALL", text, StringComparison.Ordinal);
        Assert.Contains("Laboratori Testues", text, StringComparison.Ordinal);
        Assert.Equal(adminId, await Database.ScalarAsync<Guid>("SELECT \"IssuedByUserId\" FROM billing.invoices"));

        var audit = await Database.ScalarAsync<string>("SELECT \"Changes\"::text FROM audit.entries WHERE \"Action\" = 'invoice.issued'");
        Assert.Contains(number, audit!, StringComparison.Ordinal);
        Assert.Contains($"ORD-{Year}-00001, ORD-{Year}-00002", audit!, StringComparison.Ordinal);
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{PatientMarker}%' OR \"Changes\"::text LIKE '%{SecondPatientMarker}%'"));

        // Issuing again (another key) is refused; numbers continue gap-free.
        using (var again = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(issued)}/issue", new { version = Version(issued) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(again, HttpStatusCode.Conflict, "invoice_transition_not_allowed");
        }

        var second = await IssueAsync(admin, await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)) with { PatientReference = PatientMarker }));
        Assert.Equal($"INV-{Year}-00002", second.GetProperty("number").GetString());
    }

    [Fact]
    public async Task IssuanceIsIdempotentAndConcurrentRequestsIssueOnce()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var draft = await CreateFromOrdersAsync(admin, Id(await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1))));
        var key = Guid.NewGuid();

        // Eight concurrent requests with the same key: one issuance, every response the same invoice.
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version = Version(draft) }, key.ToString(), token)));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            foreach (var response in responses)
            {
                Assert.Equal($"INV-{Year}-00001", (await JsonAsync(response)).GetProperty("number").GetString());
            }
        }
        finally
        {
            DisposeAll(responses);
        }

        // A later retry (stale version and issued status) still replays; the key elsewhere is refused.
        using (var retry = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version = Version(draft) }, key))
        {
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            Assert.Equal($"INV-{Year}-00001", (await JsonAsync(retry)).GetProperty("number").GetString());
        }

        var other = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));
        using (var reused = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(other)}/issue", new { version = Version(other) }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(reused, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        // Another user replaying the key is refused.
        await CreateUserAsync("biller", await CreateRoleAsync("Faturues", Permissions.InvoicesView, Permissions.InvoicesCreate, Permissions.PricesView));
        var biller = await SignInAsync("biller");
        using (var foreign = await SendKeyedAsync(biller, HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version = Version(draft) }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(foreign, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        using (var invalidKey = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(other)}/issue", new { version = Version(other) }, Guid.Empty))
        {
            await ProblemDetailsAssert.IsProblemAsync(invalidKey, HttpStatusCode.BadRequest, "validation_failed");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.issued'"));

        // Concurrent requests with different keys: exactly one issues, the others conflict.
        token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(other)}/issue", new { version = Version(other) }, Guid.NewGuid().ToString(), token)));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.All(responses.Where(response => response.StatusCode != HttpStatusCode.OK), response => Assert.Equal(HttpStatusCode.Conflict, response.StatusCode));
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
    }

    [Fact]
    public async Task CompetingInvoicesForTheSameOrdersIssueOnceWithoutPartialLinks()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var first = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var shared = await OrderInAsync(admin, setup.CustomerId, D, Line(setup.ModelId, 1));
        var third = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 2));
        var single = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 3));

        // Two consolidated invoices overlapping on one order, issued at the same time.
        var left = await CreateFromOrdersAsync(admin, Id(first), Id(shared));
        var right = await CreateFromOrdersAsync(admin, Id(shared), Id(third));
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        var responses = await RaceAsync(
            [Id(first), Id(shared), Id(third)],
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(left)}/issue", new { version = Version(left) }, Guid.NewGuid().ToString(), token),
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(right)}/issue", new { version = Version(right) }, Guid.NewGuid().ToString(), token));
        Guid winner;
        Guid loser;
        try
        {
            var index = Assert.Single(Enumerable.Range(0, 2), i => responses[i].StatusCode == HttpStatusCode.OK);
            await ProblemDetailsAssert.IsProblemAsync(responses[1 - index], HttpStatusCode.Conflict, "invoice_order_already_invoiced");
            (winner, loser) = index == 0 ? (Id(left), Id(right)) : (Id(right), Id(left));
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>($"SELECT count(*) FROM billing.invoice_orders WHERE \"InvoiceId\" = '{winner}' AND \"InvoiceStatus\" = 'Issued'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>($"SELECT count(*) FROM billing.invoice_orders WHERE \"InvoiceId\" = '{loser}' AND \"InvoiceStatus\" = 'Draft'")); // no partial activation
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM billing.invoice_orders WHERE \"OrderId\" = '{Id(shared)}' AND \"InvoiceStatus\" = 'Issued'"));
        Assert.Equal("Draft", await Database.ScalarAsync<string>($"SELECT \"Status\" FROM billing.invoices WHERE \"Id\" = '{loser}'"));

        // Two drafts of one order, issued at the same time with different keys.
        var a = await CreateFromOrdersAsync(admin, Id(single));
        var b = await CreateFromOrdersAsync(admin, Id(single));
        responses = await RaceAsync(
            [Id(single)],
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(a)}/issue", new { version = Version(a) }, Guid.NewGuid().ToString(), token),
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(b)}/issue", new { version = Version(b) }, Guid.NewGuid().ToString(), token));
        try
        {
            var index = Assert.Single(Enumerable.Range(0, 2), i => responses[i].StatusCode == HttpStatusCode.OK);
            await ProblemDetailsAssert.IsProblemAsync(responses[1 - index], HttpStatusCode.Conflict, "invoice_order_already_invoiced");
        }
        finally
        {
            DisposeAll(responses);
        }

        // Losers consumed no number; one PDF and one audit entry per issued invoice.
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.issued'"));
        Assert.Equal(
            $"INV-{Year}-00001,INV-{Year}-00002",
            await Database.ScalarAsync<string>("SELECT string_agg(\"Number\", ',' ORDER BY \"Number\") FROM billing.invoices WHERE \"Status\" = 'Issued'"));
    }

    [Fact]
    public async Task AFailedIssuanceConsumesNoNumberAndLeavesNoPdfLinksOrAudit()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var draft = await CreateFromOrdersAsync(admin, Id(order));

        async Task ExpectAsync(uint version, Guid? key, HttpStatusCode status, string code)
        {
            using var response = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version }, key);
            await ProblemDetailsAssert.IsProblemAsync(response, status, code);
        }

        // No laboratory name yet: nothing can be issued.
        await ExpectAsync(Version(draft), Guid.NewGuid(), HttpStatusCode.Conflict, "laboratory_settings_incomplete");

        await SetLaboratoryNameAsync();
        order = await ChangeStatusAsync(admin, order, IP); // rework: no longer eligible
        await ExpectAsync(Version(draft), Guid.NewGuid(), HttpStatusCode.Conflict, "invoice_order_not_eligible");
        order = await ChangeStatusAsync(admin, order, R);

        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = false WHERE \"Id\" = '{setup.CustomerId}'");
        await ExpectAsync(Version(draft), Guid.NewGuid(), HttpStatusCode.Conflict, "customer_inactive");
        await ExpectAsync(Version(draft) + 1, Guid.NewGuid(), HttpStatusCode.Conflict, "concurrency_conflict");
        await ExpectAsync(Version(draft), null, HttpStatusCode.BadRequest, "validation_failed");

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.issued'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.invoice_orders WHERE \"InvoiceStatus\" <> 'Draft'"));
        Assert.Equal("Draft", (await GetJsonAsync(admin, $"/api/invoices/{Id(draft)}")).GetProperty("status").GetString());

        // A rolled-back attempt leaves the sequence untouched; the rework round trip changed no billing data.
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = true WHERE \"Id\" = '{setup.CustomerId}'");
        Assert.Equal($"INV-{Year}-00001", (await IssueAsync(admin, draft)).GetProperty("number").GetString());
        Assert.Equal(R, (await GetJsonAsync(admin, $"/api/orders/{Id(order)}")).GetProperty("status").GetString());
    }

    // ---- Billing-relevant revalidation -----------------------------------------------------------------------

    [Fact]
    public async Task NonFinancialOrderChangesNeverBlockIssuance()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Ana");
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView));
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 2), Line(setup.ModelId, 1));
        var draft = await CreateFromOrdersAsync(admin, Id(order));

        // Details, assignment, teeth/shade/line order and Ready → Delivered after the draft was made.
        using (var details = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(order)}", new { dentistId, patientReference = PatientMarker, receivedDate = "2026-12-02", notes = "Shënim", version = Version(order) }))
        {
            Assert.Equal(HttpStatusCode.OK, details.StatusCode);
            order = await JsonAsync(details);
        }

        using (var assign = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(order)}/assignments", new { assigneeIds = new[] { technician }, version = Version(order) }))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
            order = await JsonAsync(assign);
        }

        var lines = order.GetProperty("items");
        using (var shade = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(order)}/items", new
        {
            items = new object[]
            {
                new { id = lines[1].GetProperty("id").GetGuid(), productId = setup.ModelId, quantity = 1 },
                new { id = lines[0].GetProperty("id").GetGuid(), productId = setup.CrownId, quantity = 2, teeth = CrownTeeth, shade = "A2" },
            },
            version = Version(order),
        }))
        {
            Assert.Equal(HttpStatusCode.OK, shade.StatusCode);
            order = await JsonAsync(shade);
        }

        order = await ChangeStatusAsync(admin, order, D);

        var issued = await IssueAsync(admin, draft);
        Assert.Equal(83355m, issued.GetProperty("total").GetDecimal());
        Assert.Equal(D, (await GetJsonAsync(admin, $"/api/orders/{Id(order)}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task FinancialOrderChangesBlockIssuanceUntilTheDraftIsRefreshed()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var other = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 1));
        var draft = await CreateFromOrdersAsync(admin, Id(order), Id(other));
        var lineId = order.GetProperty("items")[0].GetProperty("id").GetGuid();

        async Task ExpectChangedAsync(JsonElement current)
        {
            using var response = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(current)}/issue", new { version = Version(current) }, Guid.NewGuid());
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "invoice_billing_data_changed");
            Assert.DoesNotContain("39517", problem.GetRawText(), StringComparison.Ordinal);
        }

        async Task<JsonElement> ReplaceLinesAsync(object[] items)
        {
            var current = await GetJsonAsync(admin, $"/api/orders/{Id(order)}");
            using var response = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(order)}/items", new { items, version = Version(current) });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await JsonAsync(response);
        }

        // A quantity change, a manual price and an added line each invalidate the draft's copy.
        await ReplaceLinesAsync([new { id = lineId, productId = setup.CrownId, quantity = 2 }]);
        await ExpectChangedAsync(draft);
        await ReplaceLinesAsync([new { id = lineId, productId = setup.CrownId, quantity = 1, unitPrice = 30000m }]);
        await ExpectChangedAsync(draft);
        var latest = await ReplaceLinesAsync([new { id = lineId, productId = setup.CrownId, quantity = 1, unitPrice = 30000m }, Line(setup.ModelId, 1)]);
        await ExpectChangedAsync(draft);

        // Nothing was issued or changed by the refusals; the draft is never refreshed silently.
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal(draft.GetRawText(), (await GetJsonAsync(admin, $"/api/invoices/{Id(draft)}")).GetRawText());

        // Recovery: reload the same orders into the draft, review it, issue it.
        using var refresh = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(draft)}/orders", new { orderIds = new[] { Id(order), Id(other) }, version = Version(draft) });
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var refreshed = await JsonAsync(refresh);
        Assert.Equal(3, refreshed.GetProperty("items").GetArrayLength());
        Assert.Equal(latest.GetProperty("total").GetDecimal() + 4321m, refreshed.GetProperty("total").GetDecimal());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.orders_updated'"));
        var issued = await IssueAsync(admin, refreshed);
        Assert.Equal(38642m, issued.GetProperty("total").GetDecimal()); // 30000 + 4321 + 4321

        // Removing an order from a draft drops its link and lines.
        var draft2Order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var draft3Order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 3));
        var draft2 = await CreateFromOrdersAsync(admin, Id(draft2Order), Id(draft3Order));
        using var shrink = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(draft2)}/orders", new { orderIds = new[] { Id(draft3Order) }, version = Version(draft2) });
        Assert.Equal(HttpStatusCode.OK, shrink.StatusCode);
        var shrunk = await JsonAsync(shrink);
        Assert.Single(shrunk.GetProperty("orders").EnumerateArray());
        Assert.Equal(12963m, shrunk.GetProperty("total").GetDecimal());
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM billing.invoice_orders WHERE \"InvoiceId\" = '{Id(draft2)}'"));
    }

    [Fact]
    public async Task ConcurrentOrderChangesAndIssuanceEndInOneConsistentState()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);

        // A financial edit racing the issuance: either the edit wins (issuance refused) or the issuance wins (edit rolled back).
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var draft = await CreateFromOrdersAsync(admin, Id(order));
        var lineId = order.GetProperty("items")[0].GetProperty("id").GetGuid();
        var responses = await RaceAsync(
            [Id(order)],
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version = Version(draft) }, Guid.NewGuid().ToString(), token),
            () => SendRawAsync(admin, HttpMethod.Put, $"/api/orders/{Id(order)}/items", new { items = new[] { new { id = lineId, productId = setup.CrownId, quantity = 3 } }, version = Version(order) }, null, token));
        try
        {
            if (responses[0].StatusCode == HttpStatusCode.OK)
            {
                await ProblemDetailsAssert.IsProblemAsync(responses[1], HttpStatusCode.Conflict, "order_invoiced");
                Assert.Equal(1, await Database.ScalarAsync<int>($"SELECT \"Quantity\" FROM orders.order_items WHERE \"Id\" = '{lineId}'"));
            }
            else
            {
                await ProblemDetailsAssert.IsProblemAsync(responses[0], HttpStatusCode.Conflict, "invoice_billing_data_changed");
                Assert.Equal(HttpStatusCode.OK, responses[1].StatusCode);
                Assert.Equal("Draft", await Database.ScalarAsync<string>($"SELECT \"Status\" FROM billing.invoices WHERE \"Id\" = '{Id(draft)}'"));
            }
        }
        finally
        {
            DisposeAll(responses);
        }

        // Ready → Delivered racing the issuance: both succeed in either order.
        var second = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 1));
        var secondDraft = await CreateFromOrdersAsync(admin, Id(second));
        responses = await RaceAsync(
            [Id(second)],
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(secondDraft)}/issue", new { version = Version(secondDraft) }, Guid.NewGuid().ToString(), token),
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/orders/{Id(second)}/status", new { status = D, version = Version(second) }, null, token));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(D, await Database.ScalarAsync<string>($"SELECT \"Status\" FROM orders.orders WHERE \"Id\" = '{Id(second)}'"));
        Assert.Equal("Issued", await Database.ScalarAsync<string>($"SELECT \"Status\" FROM billing.invoices WHERE \"Id\" = '{Id(secondDraft)}'"));

        // Rework racing the issuance: exactly one of them wins.
        var third = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 2));
        var thirdDraft = await CreateFromOrdersAsync(admin, Id(third));
        responses = await RaceAsync(
            [Id(third)],
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(thirdDraft)}/issue", new { version = Version(thirdDraft) }, Guid.NewGuid().ToString(), token),
            () => SendRawAsync(admin, HttpMethod.Post, $"/api/orders/{Id(third)}/status", new { status = IP, version = Version(third) }, null, token));
        try
        {
            if (responses[0].StatusCode == HttpStatusCode.OK)
            {
                await ProblemDetailsAssert.IsProblemAsync(responses[1], HttpStatusCode.Conflict, "order_invoiced");
                Assert.Equal(R, await Database.ScalarAsync<string>($"SELECT \"Status\" FROM orders.orders WHERE \"Id\" = '{Id(third)}'"));
            }
            else
            {
                await ProblemDetailsAssert.IsProblemAsync(responses[0], HttpStatusCode.Conflict, "invoice_order_not_eligible");
                Assert.Equal(HttpStatusCode.OK, responses[1].StatusCode);
            }
        }
        finally
        {
            DisposeAll(responses);
        }

        // Whatever the interleaving: an order is on at most one active issued invoice, and an issued
        // invoice always equals its orders.
        Assert.Equal(0L, await Database.ScalarAsync<long>(
            """
            SELECT count(*) FROM billing.invoices i
            JOIN billing.invoice_orders l ON l."InvoiceId" = i."Id"
            JOIN orders.orders o ON o."Id" = l."OrderId"
            WHERE i."Status" = 'Issued' AND (o."Total" <> (SELECT sum(it."LineTotal") FROM billing.invoice_items it WHERE it."InvoiceId" = i."Id" AND it."SourceOrderId" = o."Id")
                OR o."Status" NOT IN ('Ready', 'Delivered'))
            """));
    }

    // ---- PDF -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task APdfFailureNeverAffectsTheIssuedInvoiceAndIsRetriedWithoutReissuing()
    {
        await CreateAdministratorAsync("admin");
        var failing = new FailingRenderer(failures: 1);
        using var factory = new TestApiFactory(Database.ConnectionString, DataRoot, configureServices: services => services.AddSingleton<IPdfRenderer>(failing));
        using var admin = factory.CreateHttpsClient();
        using (var login = await IdentityTestData.LoginAsync(admin, "admin", Password))
        {
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        }

        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var draft = await CreateFromOrdersAsync(admin, Id(await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1))));
        var key = Guid.NewGuid();
        var issued = await IssueAsync(admin, draft, key);

        Assert.Equal("Issued", issued.GetProperty("status").GetString());
        Assert.Equal("render_failed", await Database.ScalarAsync<string>("SELECT \"LastFailure\" FROM documents.document_pdfs"));
        Assert.Null(await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs"));
        var snapshot = await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs");

        // A retry of the issue request replays; it neither renders nor issues again.
        using (var retry = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version = Version(draft) }, key))
        {
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        }

        // The PDF is generated later (here on demand) from the same snapshot and number.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var download = await scope.ServiceProvider.GetRequiredService<DocumentPdfService>().OpenAsync(DocumentTypes.Invoice, Id(issued), CancellationToken.None);
            Assert.NotNull(download);
            await download!.Content.DisposeAsync();
            Assert.Equal($"INV-{Year}-00001.pdf", download.FileName);
        }

        Assert.NotNull(await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs"));
        Assert.Equal(snapshot, await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.issued'"));
        Assert.Equal("Issued", await Database.ScalarAsync<string>("SELECT \"Status\" FROM billing.invoices"));
    }

    [Fact]
    public async Task TheInvoiceSettingDecidesWhetherPatientReferencesArePrintedAndTheSnapshotStaysFixed()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync(printPatientReferences: false); // quotations print them; invoices don't
        var order = await DriveAsync(admin, await CreateOrderAsync(admin, setup.CustomerId, "ALL", PatientMarker, Line(setup.CrownId, 2)), R);
        var issued = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(order)));
        await IssueAsync(admin, await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)) with { PatientReference = SecondPatientMarker }));

        foreach (var file in Directory.GetFiles(DocumentsFolder))
        {
            var text = Documents.PdfTestData.AllText(await File.ReadAllBytesAsync(file));
            Assert.DoesNotContain(PatientMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(SecondPatientMarker, text, StringComparison.Ordinal);
        }

        Assert.Equal(2, Directory.GetFiles(DocumentsFolder).Length);

        // Later customer, catalog, order and laboratory changes never touch the issued invoice or its PDF.
        var snapshot = await Database.ScalarAsync<string>($"SELECT \"Snapshot\"::text FROM documents.document_pdfs WHERE \"DocumentId\" = '{Id(issued)}'");
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"Name\" = 'Emër i Ri' WHERE \"Id\" = '{setup.CustomerId}'");
        await Database.ExecuteAsync($"UPDATE catalog.products SET \"Name\" = 'Produkt i Ri' WHERE \"Id\" = '{setup.CrownId}'");
        await SetStandardPricesAsync(admin, setup.CrownId, all: 99000, eur: 300);
        await Database.ExecuteAsync("UPDATE settings.laboratory_settings SET \"Name\" = 'Laborator Tjetër', \"PrintPatientReferenceOnInvoices\" = true");
        await ChangeStatusAsync(admin, await GetJsonAsync(admin, $"/api/orders/{Id(order)}"), D);

        Assert.Equal(snapshot, await Database.ScalarAsync<string>($"SELECT \"Snapshot\"::text FROM documents.document_pdfs WHERE \"DocumentId\" = '{Id(issued)}'"));
        var after = await GetJsonAsync(admin, $"/api/invoices/{Id(issued)}");
        Assert.Equal(issued.GetProperty("items").GetRawText(), after.GetProperty("items").GetRawText());
        Assert.Equal(79034m, after.GetProperty("total").GetDecimal());
        Assert.Contains("Klinika Alfa", snapshot!, StringComparison.Ordinal);
        Assert.Contains("Laboratori Testues", snapshot!, StringComparison.Ordinal);
    }

    // ---- Listing, integrity and privacy --------------------------------------------------------------------

    [Fact]
    public async Task InvoicesAndEligibleOrdersAreFilteredOnTheServerBeforePaging()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var other = await CreateCustomerAsync(admin, "Studio Beta");
        await SetLaboratoryNameAsync();
        var invoicedOrder = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var issued = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(invoicedOrder)));
        await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { Currency = "EUR" });
        await CreateDirectAsync(admin, Direct(other, Line(setup.ModelId, 1)));

        async Task<int> CountAsync(string path) => (await GetJsonAsync(admin, path)).GetProperty("totalCount").GetInt32();

        Assert.Equal(3, await CountAsync("/api/invoices"));
        Assert.Equal(1, await CountAsync("/api/invoices?status=Issued"));
        Assert.Equal(2, await CountAsync("/api/invoices?status=Draft"));
        Assert.Equal(1, await CountAsync("/api/invoices?kind=Orders"));
        Assert.Equal(1, await CountAsync("/api/invoices?currency=EUR"));
        Assert.Equal(2, await CountAsync($"/api/invoices?customerId={setup.CustomerId}"));
        Assert.Equal(1, await CountAsync($"/api/invoices?orderId={Id(invoicedOrder)}"));
        Assert.Equal(1, await CountAsync("/api/invoices?search=" + issued.GetProperty("number").GetString()));
        Assert.Equal(1, await CountAsync("/api/invoices?search=beta"));
        Assert.Equal(1, await CountAsync($"/api/invoices?issueDateFrom={Today}&issueDateTo={Today}"));
        Assert.Equal(0, await CountAsync("/api/invoices?issueDateTo=2000-01-01"));
        var summary = (await GetJsonAsync(admin, "/api/invoices?status=Issued")).GetProperty("items")[0];
        Assert.Equal(1, summary.GetProperty("orderCount").GetInt32());
        Assert.Equal(1, summary.GetProperty("itemCount").GetInt32());
        Assert.Equal(39517m, summary.GetProperty("total").GetDecimal());

        var page = await GetJsonAsync(admin, "/api/invoices?page=2&pageSize=2");
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());

        foreach (var invalid in new[] { "/api/invoices?status=Paid", "/api/invoices?kind=Consolidated", "/api/invoices?currency=USD", "/api/invoices?issueDateFrom=2027-01-02&issueDateTo=2027-01-01", "/api/invoices/eligible-orders?currency=USD" })
        {
            using var response = await GetAsync(admin, invalid);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        }

        // Eligible orders: Ready/Delivered, not actively invoiced, filtered and paged by the server.
        await OrderInAsync(admin, setup.CustomerId, P, Line(setup.CrownId, 1));
        await OrderInAsync(admin, setup.CustomerId, IP, Line(setup.CrownId, 1));
        var ready = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        await OrderInAsync(admin, setup.CustomerId, D, Line(setup.ModelId, 1));
        await OrderInCurrencyAsync(admin, setup.CustomerId, D, "EUR", Line(setup.CrownId, 1));
        await OrderInAsync(admin, other, R, Line(setup.ModelId, 1));

        Assert.Equal(4, await CountAsync("/api/invoices/eligible-orders"));
        Assert.Equal(3, await CountAsync($"/api/invoices/eligible-orders?customerId={setup.CustomerId}"));
        Assert.Equal(1, await CountAsync("/api/invoices/eligible-orders?currency=EUR"));
        Assert.Equal(1, await CountAsync("/api/invoices/eligible-orders?search=" + ready.GetProperty("number").GetString()));
        Assert.Equal(0, await CountAsync("/api/invoices/eligible-orders?search=" + invoicedOrder.GetProperty("number").GetString()));
        var eligible = await GetJsonAsync(admin, "/api/invoices/eligible-orders?page=2&pageSize=3");
        Assert.Equal(4, eligible.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, eligible.GetProperty("items").GetArrayLength());
        Assert.DoesNotContain("patientReference", eligible.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HistoricalReferencesActiveLinksAndIssuedFieldsAreProtectedByTheDatabase()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var issued = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(order)));
        var draft = await CreateFromOrdersAsync(admin, Id(await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 1))));
        var direct = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));

        foreach (var (sql, state) in new[]
        {
            ($"DELETE FROM catalog.products WHERE \"Id\" = '{setup.CrownId}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"DELETE FROM customers.customers WHERE \"Id\" = '{setup.CustomerId}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"DELETE FROM orders.orders WHERE \"Id\" = '{Id(order)}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"UPDATE billing.invoices SET \"Number\" = 'INV-{Year}-00099' WHERE \"Id\" = '{Id(issued)}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"UPDATE billing.invoices SET \"PdfId\" = NULL WHERE \"Id\" = '{Id(issued)}'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE billing.invoices SET \"Status\" = 'Draft' WHERE \"Id\" = '{Id(issued)}'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE billing.invoice_items SET \"LineTotal\" = 1 WHERE \"InvoiceId\" = '{Id(issued)}'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE billing.invoices SET \"Currency\" = 'EUR' WHERE \"Id\" = '{Id(draft)}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"UPDATE billing.invoices SET \"Kind\" = 'Direct' WHERE \"Id\" = '{Id(draft)}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"UPDATE billing.invoices SET \"PatientReference\" = 'x' WHERE \"Id\" = '{Id(draft)}'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE billing.invoice_items SET \"SourceOrderId\" = '{Id(order)}' WHERE \"InvoiceId\" = '{Id(direct)}'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE billing.invoice_orders SET \"InvoiceStatus\" = 'Issued' WHERE \"InvoiceId\" = '{Id(draft)}'", PostgresErrorCodes.ForeignKeyViolation), // links follow the invoice
            ($"UPDATE billing.invoice_orders SET \"OrderId\" = '{Id(order)}' WHERE \"InvoiceId\" = '{Id(draft)}'", PostgresErrorCodes.ForeignKeyViolation),
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(sql));
            Assert.Equal(state, exception.SqlState);
        }

        // The active-order guarantee is a partial unique index on the issued links.
        var definition = await Database.ScalarAsync<string>("SELECT indexdef FROM pg_indexes WHERE schemaname = 'billing' AND indexname = 'IX_invoice_orders_OrderId_active'");
        Assert.Contains("UNIQUE", definition!, StringComparison.Ordinal);
        Assert.Contains("'Issued'", definition!, StringComparison.Ordinal);
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.invoices WHERE \"Status\" = 'Issued'"));
    }

    [Fact]
    public async Task PatientReferencesNeverAppearInErrorsLogsOrAuditValuesAndAmountsAreProtectedInTheAudit()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();

        using (var tooLong = await SendAsync(admin, HttpMethod.Post, "/api/invoices", Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = PatientMarker + new string('Q', 100) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(tooLong, HttpStatusCode.BadRequest, "validation_failed");
            Assert.DoesNotContain(PatientMarker, await tooLong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var draft = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = PatientMarker });
        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(draft)}", new { patientReference = PatientMarker + "-2", version = Version(draft) }))
        {
            draft = await JsonAsync(update);
        }

        await IssueAsync(admin, draft);
        var order = await DriveAsync(admin, await CreateOrderAsync(admin, setup.CustomerId, "ALL", SecondPatientMarker, Line(setup.ModelId, 1)), R);
        await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(order)));

        foreach (var marker in new[] { PatientMarker, SecondPatientMarker })
        {
            Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{marker}%'"));
            foreach (var logEvent in Factory.Logs.Events)
            {
                Assert.DoesNotContain(marker, logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
                Assert.DoesNotContain(marker, string.Join(' ', logEvent.Properties.Values), StringComparison.Ordinal);
                Assert.DoesNotContain(marker, logEvent.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
            }
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'invoice.updated' AND \"Changes\"::text LIKE '%patientReferenceChanged%'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" LIKE 'invoice.%' AND (\"Changes\"::text LIKE '%StoredName%' OR \"Changes\"::text LIKE '%.pdf%' OR \"Changes\"::text LIKE '%Snapshot%')"));

        // Created and issued amounts are audit values protected by Prices.View.
        await CreateUserAsync("auditor", await CreateRoleAsync("Auditor", Permissions.AuditView));
        var auditor = await SignInAsync("auditor");
        foreach (var action in new[] { "invoice.created", "invoice.issued" })
        {
            var entries = await GetJsonAsync(auditor, "/api/audit?action=" + action);
            foreach (var entry in entries.GetProperty("items").EnumerateArray())
            {
                var changes = JsonDocument.Parse(entry.GetProperty("changes").GetString()!).RootElement;
                Assert.True(changes.GetProperty("totalChanged").GetBoolean());
                Assert.False(changes.TryGetProperty("total", out _));
            }
        }

        var issuedEntry = (await GetJsonAsync(auditor, "/api/audit?action=invoice.issued")).GetProperty("items")[0];
        var visible = JsonDocument.Parse(issuedEntry.GetProperty("changes").GetString()!).RootElement;
        Assert.StartsWith("INV-", visible.GetProperty("number").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Fails the first renderings (with document content in the message), then renders normally.</summary>
    private sealed class FailingRenderer(int failures) : IPdfRenderer
    {
        private readonly MigraDocPdfRenderer _inner = new();
        private int _remaining = failures;

        public byte[] Render(DocumentSnapshot snapshot, int templateVersion, byte[]? logo) =>
            Interlocked.Decrement(ref _remaining) >= 0
                ? throw new InvalidOperationException("render failed for " + snapshot.Customer.Name)
                : _inner.Render(snapshot, templateVersion, logo);
    }
}
