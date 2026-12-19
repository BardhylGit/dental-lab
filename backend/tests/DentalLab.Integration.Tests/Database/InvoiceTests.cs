using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Domain.Common;
using DentalLab.Infrastructure.Documents;
using DentalLab.Integration.Tests.Api;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Invoices (T23) against real PostgreSQL and the real API: permissions and amount hiding, direct drafts
/// priced by the server, drafts of one or several whole orders copying their snapshots, draft editing,
/// drafts reserving nothing, idempotent transactional issuance with order revalidation and active order
/// links, concurrency, PDF generation after the commit, database guarantees, privacy, and the order
/// lifecycle restrictions of actively invoiced orders.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed partial class InvoiceTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    // No hyphens: the PDF may wrap a line at a hyphen, which would split the marker in the extracted text.
    private const string PatientMarker = "PACINV7731";
    private const string SecondPatientMarker = "PACINV8842";
    private const string P = "Pending";
    private const string IP = "InProgress";
    private const string R = "Ready";
    private const string D = "Delivered";

    private static int Year => BusinessCalendar.Today(TimeProvider.System).Year;

    private static string Today => BusinessCalendar.Today(TimeProvider.System).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private string DocumentsFolder => Path.Combine(DataRoot, "files", DocumentPdfStore.Folder);

    // ---- Permissions and amount hiding --------------------------------------------------------------------

    [Fact]
    public async Task EveryInvoiceEndpointRequiresItsPermissions()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var direct = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)));
        var fromOrders = await CreateFromOrdersAsync(admin, Id(order));
        var id = Id(direct);
        var version = Version(direct);

        await CreateUserAsync("none", await CreateRoleAsync("Asgjë", Permissions.OrdersView, Permissions.PricesView));
        await CreateUserAsync("creatorNoPrices", await CreateRoleAsync("Krijues pa çmime", Permissions.InvoicesView, Permissions.InvoicesCreate, Permissions.OrdersView));
        await CreateUserAsync("creatorNoOrders", await CreateRoleAsync("Krijues pa porosi", Permissions.InvoicesView, Permissions.InvoicesCreate, Permissions.PricesView));
        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.InvoicesView, Permissions.PricesView, Permissions.OrdersView, Permissions.InvoicesCancel));
        var none = await SignInAsync("none");
        var creatorNoPrices = await SignInAsync("creatorNoPrices");
        var creatorNoOrders = await SignInAsync("creatorNoOrders");
        var viewer = await SignInAsync("viewer");

        using (var anonymous = await GetAsync(NewClient(), "/api/invoices"))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        var forbiddenReads = new (HttpClient Client, string Path)[]
        {
            (none, "/api/invoices"),
            (none, $"/api/invoices/{id}"),
            (none, "/api/invoices/eligible-orders"),
            (viewer, "/api/invoices/eligible-orders"),
            (creatorNoOrders, "/api/invoices/eligible-orders"),
        };
        foreach (var (client, path) in forbiddenReads)
        {
            using var forbidden = await GetAsync(client, path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        var forbiddenWrites = new (HttpClient Client, string Method, string Path, object Body)[]
        {
            (none, "POST", "/api/invoices", Direct(setup.CustomerId, Line(setup.CrownId, 1))),
            (creatorNoPrices, "POST", "/api/invoices", Direct(setup.CustomerId, Line(setup.CrownId, 1))),
            (creatorNoPrices, "POST", "/api/invoices/from-orders", new { orderIds = new[] { Id(order) } }),
            (creatorNoOrders, "POST", "/api/invoices/from-orders", new { orderIds = new[] { Id(order) } }),
            (creatorNoPrices, "PUT", $"/api/invoices/{id}/items", new { items = new[] { Line(setup.CrownId, 2) }, version }),
            (creatorNoPrices, "PUT", $"/api/invoices/{Id(fromOrders)}/orders", new { orderIds = new[] { Id(order) }, version = Version(fromOrders) }),
            (creatorNoOrders, "PUT", $"/api/invoices/{Id(fromOrders)}/orders", new { orderIds = new[] { Id(order) }, version = Version(fromOrders) }),
            (creatorNoPrices, "POST", $"/api/invoices/{id}/issue", new { version }),
            (viewer, "POST", "/api/invoices", Direct(setup.CustomerId, Line(setup.CrownId, 1))),
            (viewer, "POST", "/api/invoices/from-orders", new { orderIds = new[] { Id(order) } }),
            (viewer, "PUT", $"/api/invoices/{id}", new { notes = "x", version }),
            (viewer, "PUT", $"/api/invoices/{id}/items", new { items = new[] { Line(setup.CrownId, 2) }, version }),
            (viewer, "POST", $"/api/invoices/{id}/issue", new { version }),
        };
        foreach (var (client, method, path, body) in forbiddenWrites)
        {
            using var response = await SendKeyedAsync(client, new HttpMethod(method), path, body, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.invoices"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.invoices WHERE \"Status\" <> 'Draft'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" LIKE 'invoice.%' AND \"Action\" <> 'invoice.created'"));
    }

    [Fact]
    public async Task UsersWithoutPricesViewSeeInvoicesAndEligibleOrdersWithoutAmounts()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 3), Line(setup.ModelId, 1));
        var draft = await CreateFromOrdersAsync(admin, Id(order));
        await CreateUserAsync("clerk", await CreateRoleAsync("Sportel", Permissions.InvoicesView, Permissions.InvoicesCreate, Permissions.OrdersView));
        var clerk = await SignInAsync("clerk");
        string[] amounts = ["39517", "118551", "122872", "4321"];

        foreach (var path in new[] { "/api/invoices", $"/api/invoices/{Id(draft)}", "/api/invoices/eligible-orders" })
        {
            using var response = await GetAsync(clerk, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("\"prices\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"total\"", text, StringComparison.Ordinal);
            AssertContainsNone(text, amounts);
        }

        // The details edit works without Prices.View; the response carries no amounts.
        using var update = await SendAsync(clerk, HttpMethod.Put, $"/api/invoices/{Id(draft)}", new { notes = "Shënim", version = Version(draft) });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        AssertContainsNone(await update.Content.ReadAsStringAsync(), amounts);

        Assert.Equal(122872m, (await GetJsonAsync(admin, $"/api/invoices/{Id(draft)}")).GetProperty("total").GetDecimal());
        Assert.Equal(122872m, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("items")[0].GetProperty("total").GetDecimal());
    }

    // ---- Direct drafts and pricing -------------------------------------------------------------------------

    [Fact]
    public async Task ADirectDraftIsPricedByTheServerWithCustomerStandardZeroAndManualPrices()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Ilir");
        await CreateCustomerPriceAsync(admin, setup.CustomerId, setup.CrownId, "ALL", 35000);
        await CreateCustomerPriceAsync(admin, setup.CustomerId, setup.BridgeId, "ALL", 0);

        var draft = await CreateDirectAsync(admin, Direct(setup.CustomerId,
                Line(setup.CrownId, 2), Line(setup.ModelId, 3), Line(setup.BridgeId, 1), Line(setup.UnpricedId, 1, 1500))
            with { DentistId = dentistId, PatientReference = PatientMarker, Notes = "Faturë direkte" });

        Assert.Equal("Draft", draft.GetProperty("status").GetString());
        Assert.Equal("Direct", draft.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("number").ValueKind);
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("issueDate").ValueKind);
        Assert.Equal("Dr. Ilir", draft.GetProperty("dentist").GetProperty("name").GetString());
        Assert.Equal(PatientMarker, draft.GetProperty("patientReference").GetString());
        Assert.Equal(0, draft.GetProperty("orders").GetArrayLength());
        var items = draft.GetProperty("items");
        AssertPrices(items[0], "39517", "35000", "35000", "Customer", "70000");
        AssertPrices(items[1], "4321", "4321", "4321", "Standard", "12963");
        AssertPrices(items[2], "null", "0", "0", "Customer", "0");
        AssertPrices(items[3], "null", "null", "1500", "Manual", "1500");
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("sourceOrder").ValueKind);
        Assert.Equal(84463m, draft.GetProperty("total").GetDecimal());
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'")); // drafts consume no number

        // EUR: line totals rounded away from zero at two decimals, then summed.
        var eur = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 3), Line(setup.UnpricedId, 7, 0.15m)) with { Currency = "EUR" });
        AssertPrices(eur.GetProperty("items")[0], "125.35", "125.35", "125.35", "Standard", "376.05");
        AssertPrices(eur.GetProperty("items")[1], "null", "null", "0.15", "Manual", "1.05");
        Assert.Equal(377.10m, eur.GetProperty("total").GetDecimal());
        Assert.Equal(377.10m, await Database.ScalarAsync<decimal>($"SELECT \"Total\" FROM billing.invoices WHERE \"Id\" = '{Id(eur)}'"));
    }

    [Fact]
    public async Task DirectDraftsRejectMissingPricesUnauthorizedOverridesAndIneligibleParties()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var otherCustomer = await CreateCustomerAsync(admin, "Klinika Tjetër");
        var foreignDentist = await CreateDentistAsync(admin, otherCustomer, "Dr. Huaj");
        await CreateUserAsync("biller", await CreateRoleAsync("Faturues", Permissions.InvoicesView, Permissions.InvoicesCreate, Permissions.PricesView));
        var biller = await SignInAsync("biller");

        async Task ExpectAsync(HttpClient client, object body, HttpStatusCode status, string code)
        {
            using var response = await SendAsync(client, HttpMethod.Post, "/api/invoices", body);
            await ProblemDetailsAssert.IsProblemAsync(response, status, code);
        }

        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.UnpricedId, 1)), HttpStatusCode.Conflict, "price_missing");
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)) with { Currency = "EUR" }, HttpStatusCode.Conflict, "price_missing"); // never converted
        await ExpectAsync(biller, Direct(setup.CustomerId, Line(setup.CrownId, 1, 100)), HttpStatusCode.Forbidden, "price_override_forbidden");
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1, 100.5m)), HttpStatusCode.BadRequest, "validation_failed"); // ALL has no decimals
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 0)), HttpStatusCode.BadRequest, "validation_failed");
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { Currency = "USD" }, HttpStatusCode.BadRequest, "validation_failed");
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { DentistId = foreignDentist }, HttpStatusCode.BadRequest, "validation_failed");
        await ExpectAsync(admin, Direct(Guid.NewGuid(), Line(setup.CrownId, 1)), HttpStatusCode.BadRequest, "validation_failed");
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1, Currencies.MaxAmount), Line(setup.CrownId, 1, Currencies.MaxAmount)), HttpStatusCode.BadRequest, "validation_failed"); // total overflow

        await Database.ExecuteAsync($"UPDATE catalog.products SET \"IsActive\" = false WHERE \"Id\" = '{setup.ModelId}'");
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)), HttpStatusCode.Conflict, "product_inactive");
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = false WHERE \"Id\" = '{setup.CustomerId}'");
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)), HttpStatusCode.Conflict, "customer_inactive");

        // The biller's own (non-manual) draft works.
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = true WHERE \"Id\" = '{setup.CustomerId}'");
        await CreateDirectAsync(biller, Direct(setup.CustomerId, Line(setup.CrownId, 1)));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.invoices"));
    }

    // ---- Invoices from orders -------------------------------------------------------------------------------

    [Fact]
    public async Task AnInvoiceFromOneOrderCopiesItsSnapshotsWithoutRepricingAndNeverChangesTheOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Ana");
        var order = await CreateOrderAsync(admin, setup.CustomerId, "ALL", PatientMarker, Line(setup.CrownId, 2, 30000), Line(setup.ModelId, 1));
        using (var details = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(order)}", new { dentistId, patientReference = PatientMarker, receivedDate = "2026-12-01", version = Version(order) }))
        {
            Assert.Equal(HttpStatusCode.OK, details.StatusCode);
            order = await JsonAsync(details);
        }

        order = await DriveAsync(admin, order, R);

        // Catalog prices change before the copy: the copy keeps the order's snapshots (no repricing). The
        // biller has no Prices.Override: a copied manual price is not a new override.
        await SetStandardPricesAsync(admin, setup.CrownId, all: 50000, eur: 200);
        await CreateUserAsync("biller", await CreateRoleAsync("Faturues", Permissions.InvoicesView, Permissions.InvoicesCreate, Permissions.PricesView, Permissions.OrdersView));
        var biller = await SignInAsync("biller");
        var orderBefore = StoredOrder(await GetJsonAsync(admin, $"/api/orders/{Id(order)}"), invoiced: false);

        using var created = await SendAsync(biller, HttpMethod.Post, "/api/invoices/from-orders", new { orderIds = new[] { Id(order) }, notes = "Nga porosia" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var invoice = await JsonAsync(created);
        var orderNumber = $"ORD-{Year}-00001";
        Assert.Equal("Orders", invoice.GetProperty("kind").GetString());
        Assert.Equal(setup.CustomerId, invoice.GetProperty("customer").GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, invoice.GetProperty("dentist").ValueKind);
        Assert.Equal(JsonValueKind.Null, invoice.GetProperty("patientReference").ValueKind);
        Assert.Equal("ALL", invoice.GetProperty("currency").GetString());
        Assert.Equal(orderNumber, Assert.Single(invoice.GetProperty("orders").EnumerateArray()).GetProperty("number").GetString());
        var items = invoice.GetProperty("items");
        var orderItems = JsonDocument.Parse(orderBefore).RootElement.GetProperty("items");
        AssertPrices(items[0], "39517", "39517", "30000", "Manual", "60000");
        AssertPrices(items[1], "4321", "4321", "4321", "Standard", "4321");
        for (var index = 0; index < 2; index++)
        {
            Assert.Equal(orderNumber, items[index].GetProperty("sourceOrder").GetProperty("number").GetString());
            Assert.Equal(orderItems[index].GetProperty("id").GetGuid(), items[index].GetProperty("sourceOrderItemId").GetGuid());
            Assert.Equal(orderItems[index].GetProperty("prices").GetRawText(), items[index].GetProperty("prices").GetRawText());
        }

        Assert.Equal(64321m, invoice.GetProperty("total").GetDecimal());

        // Order lines are never edited on the invoice; dentist and patient come from the order.
        using (var lines = await SendAsync(biller, HttpMethod.Put, $"/api/invoices/{Id(invoice)}/items", new { items = new[] { Line(setup.CrownId, 1) }, version = Version(invoice) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(lines, HttpStatusCode.Conflict, "invoice_kind_mismatch");
        }

        using (var patient = await SendAsync(biller, HttpMethod.Put, $"/api/invoices/{Id(invoice)}", new { patientReference = PatientMarker, version = Version(invoice) }))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(patient, HttpStatusCode.BadRequest, "validation_failed");
            Assert.DoesNotContain(PatientMarker, problem.GetRawText(), StringComparison.Ordinal);
        }

        using (var dentist = await SendAsync(biller, HttpMethod.Put, $"/api/invoices/{Id(invoice)}", new { dentistId, version = Version(invoice) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(dentist, HttpStatusCode.BadRequest, "validation_failed");
        }

        // Issuing leaves the order untouched (status, version, lines, totals).
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(biller, invoice);
        Assert.Equal(invoice.GetProperty("items").GetRawText(), issued.GetProperty("items").GetRawText());
        Assert.Equal(orderBefore, StoredOrder(await GetJsonAsync(admin, $"/api/orders/{Id(order)}"), invoiced: true));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.order_items"));
    }

    [Fact]
    public async Task AConsolidatedInvoiceCopiesWholeOrdersOfOneCustomerAndCurrency()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var first = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var second = await OrderInAsync(admin, setup.CustomerId, D, Line(setup.ModelId, 2));
        var third = await OrderInAsync(admin, setup.CustomerId, D, Line(setup.CrownId, 1), Line(setup.ModelId, 1));

        var invoice = await CreateFromOrdersAsync(admin, Id(third), Id(first), Id(second));
        var numbers = invoice.GetProperty("orders").EnumerateArray().Select(order => order.GetProperty("number").GetString()!).ToArray();
        Assert.Equal([$"ORD-{Year}-00001", $"ORD-{Year}-00002", $"ORD-{Year}-00003"], numbers);
        var items = invoice.GetProperty("items");
        Assert.Equal(4, items.GetArrayLength());
        Assert.Equal(
            [$"ORD-{Year}-00001", $"ORD-{Year}-00002", $"ORD-{Year}-00003", $"ORD-{Year}-00003"],
            items.EnumerateArray().Select(item => item.GetProperty("sourceOrder").GetProperty("number").GetString()!).ToArray());
        Assert.Equal([1, 2, 3, 4], items.EnumerateArray().Select(item => item.GetProperty("lineNumber").GetInt32()).ToArray());
        AssertPrices(items[1], "4321", "4321", "4321", "Standard", "8642");
        Assert.Equal(91997m, invoice.GetProperty("total").GetDecimal()); // 39517 + 8642 + 39517 + 4321

        // Ineligible selections are refused and create nothing.
        var other = await CreateCustomerAsync(admin, "Studio Beta");
        var otherOrder = await OrderInAsync(admin, other, R, Line(setup.CrownId, 1));
        var eurOrder = await OrderInCurrencyAsync(admin, setup.CustomerId, R, "EUR", Line(setup.CrownId, 1));
        var pending = await OrderInAsync(admin, setup.CustomerId, P, Line(setup.CrownId, 1));
        var inProgress = await OrderInAsync(admin, setup.CustomerId, IP, Line(setup.CrownId, 1));
        var cancelled = await CreateOrderAsync(admin, setup.CustomerId, "ALL", null, Line(setup.CrownId, 1));
        using (var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(cancelled)}/cancel", new { reason = "Anuluar", version = Version(cancelled) }))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        async Task ExpectAsync(object body, HttpStatusCode status, string code, string? field = null)
        {
            using var response = await SendAsync(admin, HttpMethod.Post, "/api/invoices/from-orders", body);
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, status, code);
            if (field is not null)
            {
                Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.GetRawText());
            }
        }

        await ExpectAsync(new { orderIds = new[] { Id(first), Id(otherOrder) } }, HttpStatusCode.Conflict, "invoice_orders_mismatch");
        await ExpectAsync(new { orderIds = new[] { Id(first), Id(eurOrder) } }, HttpStatusCode.Conflict, "invoice_orders_mismatch");
        await ExpectAsync(new { orderIds = new[] { Id(first), Id(pending) } }, HttpStatusCode.Conflict, "invoice_order_not_eligible");
        await ExpectAsync(new { orderIds = new[] { Id(inProgress) } }, HttpStatusCode.Conflict, "invoice_order_not_eligible");
        await ExpectAsync(new { orderIds = new[] { Id(cancelled) } }, HttpStatusCode.Conflict, "invoice_order_not_eligible");
        await ExpectAsync(new { orderIds = new[] { Id(first), Guid.NewGuid() } }, HttpStatusCode.BadRequest, "validation_failed", "orderIds[1]");
        await ExpectAsync(new { orderIds = new[] { Id(first), Id(first) } }, HttpStatusCode.BadRequest, "validation_failed");
        await ExpectAsync(new { orderIds = Array.Empty<Guid>() }, HttpStatusCode.BadRequest, "validation_failed");
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = false WHERE \"Id\" = '{setup.CustomerId}'");
        await ExpectAsync(new { orderIds = new[] { Id(first) } }, HttpStatusCode.Conflict, "customer_inactive");

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.invoices"));

        // A single EUR order makes an EUR invoice with the order's two-decimal amounts.
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = true WHERE \"Id\" = '{setup.CustomerId}'");
        var eur = await CreateFromOrdersAsync(admin, Id(eurOrder));
        Assert.Equal("EUR", eur.GetProperty("currency").GetString());
        Assert.Equal(125.35m, eur.GetProperty("total").GetDecimal());
    }

    // ---- Drafts --------------------------------------------------------------------------------------------

    [Fact]
    public async Task DraftsReserveNothingAndOnlyOneIssuedInvoiceHoldsAnOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var first = await CreateFromOrdersAsync(admin, Id(order));
        var second = await CreateFromOrdersAsync(admin, Id(order));

        Assert.Equal(1, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32()); // drafts reserve nothing

        var issued = await IssueAsync(admin, first);
        Assert.Equal(0, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32());

        using (var issue = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/invoices/{Id(second)}/issue", new { version = Version(second) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(issue, HttpStatusCode.Conflict, "invoice_order_already_invoiced");
        }

        using (var create = await SendAsync(admin, HttpMethod.Post, "/api/invoices/from-orders", new { orderIds = new[] { Id(order) } }))
        {
            await ProblemDetailsAssert.IsProblemAsync(create, HttpStatusCode.Conflict, "invoice_order_already_invoiced");
        }

        using (var replace = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(second)}/orders", new { orderIds = new[] { Id(order) }, version = Version(second) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(replace, HttpStatusCode.Conflict, "invoice_order_already_invoiced");
        }

        Assert.Equal("Draft", (await GetJsonAsync(admin, $"/api/invoices/{Id(second)}")).GetProperty("status").GetString());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'INV'"));
        Assert.Equal("Draft,Issued", await Database.ScalarAsync<string>($"SELECT string_agg(\"InvoiceStatus\", ',' ORDER BY \"InvoiceStatus\") FROM billing.invoice_orders WHERE \"OrderId\" = '{Id(order)}'"));

        // Cancelling the issued invoice (T24, through the API) releases the order through the cascading foreign key.
        await CancelInvoiceAsync(admin, issued);
        Assert.Equal("Cancelled,Draft", await Database.ScalarAsync<string>($"SELECT string_agg(\"InvoiceStatus\", ',' ORDER BY \"InvoiceStatus\") FROM billing.invoice_orders WHERE \"OrderId\" = '{Id(order)}'"));
        Assert.Equal(1, (await GetJsonAsync(admin, "/api/invoices/eligible-orders")).GetProperty("totalCount").GetInt32());
        Assert.Equal($"INV-{Year}-00002", (await IssueAsync(admin, second)).GetProperty("number").GetString());
    }

    [Fact]
    public async Task DirectDraftsAreEditedWithVersionsAndIssuedInvoicesAreImmutable()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await CreateUserAsync("biller", await CreateRoleAsync("Faturues", Permissions.InvoicesView, Permissions.InvoicesCreate, Permissions.PricesView, Permissions.OrdersView));
        var biller = await SignInAsync("biller");
        var draft = await CreateDirectAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1), Line(setup.ModelId, 2)));
        var crownLine = draft.GetProperty("items")[0].GetProperty("id").GetGuid();
        var modelLine = draft.GetProperty("items")[1].GetProperty("id").GetGuid();

        // The catalog changes; the kept line keeps its snapshot, the new line gets today's price.
        await SetStandardPricesAsync(admin, setup.CrownId, all: 41000, eur: 130);
        using var replace = await SendAsync(biller, HttpMethod.Put, $"/api/invoices/{Id(draft)}/items", new
        {
            items = new object[] { new { id = crownLine, productId = setup.CrownId, quantity = 2 }, Line(setup.CrownId, 1) },
            version = Version(draft),
        });
        Assert.Equal(HttpStatusCode.OK, replace.StatusCode);
        var edited = await JsonAsync(replace);
        AssertPrices(edited.GetProperty("items")[0], "39517", "39517", "39517", "Standard", "79034");
        AssertPrices(edited.GetProperty("items")[1], "41000", "41000", "41000", "Standard", "41000");
        Assert.Equal(120034m, edited.GetProperty("total").GetDecimal());

        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(draft)}", new { notes = "x", version = Version(draft) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        using (var manual = await SendAsync(biller, HttpMethod.Put, $"/api/invoices/{Id(draft)}/items", new
        {
            items = new object[] { new { id = crownLine, productId = setup.CrownId, quantity = 2, unitPrice = 1m } },
            version = Version(edited),
        }))
        {
            await ProblemDetailsAssert.IsProblemAsync(manual, HttpStatusCode.Forbidden, "price_override_forbidden");
        }

        using (var foreign = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(draft)}/items", new
        {
            items = new object[] { new { id = modelLine, productId = setup.ModelId, quantity = 1 } }, // removed above
            version = Version(edited),
        }))
        {
            await ProblemDetailsAssert.IsProblemAsync(foreign, HttpStatusCode.BadRequest, "validation_failed");
        }

        using (var orders = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(draft)}/orders", new { orderIds = new[] { Guid.NewGuid() }, version = Version(edited) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(orders, HttpStatusCode.Conflict, "invoice_kind_mismatch");
        }

        // An authorized manual price on an existing line.
        using (var overridden = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(draft)}/items", new
        {
            items = new object[] { new { id = crownLine, productId = setup.CrownId, quantity = 2, unitPrice = 30000m } },
            version = Version(edited),
        }))
        {
            Assert.Equal(HttpStatusCode.OK, overridden.StatusCode);
            edited = await JsonAsync(overridden);
            AssertPrices(edited.GetProperty("items")[0], "39517", "39517", "30000", "Manual", "60000");
        }

        // Detail edits keep every financial snapshot.
        using var details = await SendAsync(admin, HttpMethod.Put, $"/api/invoices/{Id(draft)}", new { patientReference = PatientMarker, notes = "Ndryshuar", version = Version(edited) });
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        var afterDetails = await JsonAsync(details);
        Assert.Equal(edited.GetProperty("items").GetRawText(), afterDetails.GetProperty("items").GetRawText());
        Assert.Equal(60000m, afterDetails.GetProperty("total").GetDecimal());

        // Once issued, nothing can be edited.
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(admin, afterDetails);
        var rejected = new (string Path, object Body)[]
        {
            ($"/api/invoices/{Id(issued)}", new { notes = "Pas lëshimit", version = Version(issued) }),
            ($"/api/invoices/{Id(issued)}/items", new { items = new[] { Line(setup.CrownId, 1) }, version = Version(issued) }),
            ($"/api/invoices/{Id(issued)}/orders", new { orderIds = new[] { Guid.NewGuid() }, version = Version(issued) }),
        };
        foreach (var (path, body) in rejected)
        {
            using var response = await SendAsync(admin, HttpMethod.Put, path, body);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "invoice_not_editable");
        }

        Assert.Equal(StoredInvoice(issued, paymentStatus: null), StoredInvoice(await GetJsonAsync(admin, $"/api/invoices/{Id(issued)}"), "Unpaid"));
    }

    // ---- Helpers --------------------------------------------------------------------------------------------

    /// <summary>A customer (default ALL) and products: crown ALL 39517 / EUR 125.35, model ALL 4321, bridge and unpriced without standard prices.</summary>
    private static async Task<Setup> SetUpAsync(HttpClient admin)
    {
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var crown = await CreateProductAsync(admin, "KZ-01");
        var model = await CreateProductAsync(admin, "MD-01");
        var bridge = await CreateProductAsync(admin, "UR-01");
        var unpriced = await CreateProductAsync(admin, "PA-01");
        await SetStandardPricesAsync(admin, crown, all: 39517, eur: 125.35m);
        await SetStandardPricesAsync(admin, model, all: 4321, eur: null);
        return new Setup(customerId, crown, model, bridge, unpriced);
    }

    private sealed record Setup(Guid CustomerId, Guid CrownId, Guid ModelId, Guid BridgeId, Guid UnpricedId);

    private sealed record DirectBody(Guid CustomerId, Guid? DentistId, string Currency, string? PatientReference, string? Notes, object[] Items);

    private static DirectBody Direct(Guid customerId, params object[] items) => new(customerId, null, "ALL", null, null, items);

    private static object Line(Guid productId, int quantity, decimal? unitPrice = null) => new { productId, quantity, unitPrice };

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();

    private static uint Version(JsonElement element) => element.GetProperty("version").GetUInt32();

    /// <summary>Laboratory name set (needed to issue); patient references printed on invoices unless told otherwise.</summary>
    private Task SetLaboratoryNameAsync(bool printPatientReferences = true) =>
        Database.ExecuteAsync($"UPDATE settings.laboratory_settings SET \"Name\" = 'Laboratori Testues', \"PrintPatientReferenceOnInvoices\" = {(printPatientReferences ? "true" : "false")}, \"PrintPatientReferenceOnQuotations\" = true");

    private static void AssertPrices(JsonElement item, string standard, string suggested, string unit, string source, string line)
    {
        var prices = item.GetProperty("prices");
        Assert.Equal(standard, prices.GetProperty("standardPrice").GetRawText());
        Assert.Equal(suggested, prices.GetProperty("suggestedPrice").GetRawText());
        Assert.Equal(unit, prices.GetProperty("unitPrice").GetRawText());
        Assert.Equal(source, prices.GetProperty("priceSource").GetString());
        Assert.Equal(line, prices.GetProperty("lineTotal").GetRawText());
    }

    private static void AssertContainsNone(string text, IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        }
    }

    private static async Task<JsonElement> CreateDirectAsync(HttpClient client, DirectBody body)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/invoices", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<JsonElement> CreateFromOrdersAsync(HttpClient client, params Guid[] orderIds)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/invoices/from-orders", new { orderIds });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>Issues with the given idempotency key (a fresh one by default).</summary>
    private static async Task<JsonElement> IssueAsync(HttpClient client, JsonElement draft, Guid? key = null)
    {
        using var response = await SendKeyedAsync(client, HttpMethod.Post, $"/api/invoices/{Id(draft)}/issue", new { version = Version(draft) }, key ?? Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>Cancels the invoice through the API at the version given (asserts success).</summary>
    private static async Task<JsonElement> CancelInvoiceAsync(HttpClient client, JsonElement invoice, string reason = "Gabim në faturë")
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/invoices/{Id(invoice)}/cancel", new { reason, version = Version(invoice) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cancelled = await JsonAsync(response);
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        return cancelled;
    }

    private static async Task<JsonElement> CreateOrderAsync(HttpClient client, Guid customerId, string currency, string? patientReference, params object[] items)
    {
        using var response = await SendKeyedAsync(client, HttpMethod.Post, "/api/orders", new { customerId, currency, patientReference, items }, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>A new ALL order brought to <paramref name="status"/> through the API.</summary>
    private static Task<JsonElement> OrderInAsync(HttpClient client, Guid customerId, string status, params object[] items) =>
        OrderInCurrencyAsync(client, customerId, status, "ALL", items);

    private static async Task<JsonElement> OrderInCurrencyAsync(HttpClient client, Guid customerId, string status, string currency, params object[] items) =>
        await DriveAsync(client, await CreateOrderAsync(client, customerId, currency, null, items), status);

    /// <summary>Moves a Pending order forward along the shortest allowed path; returns the order as last seen.</summary>
    private static async Task<JsonElement> DriveAsync(HttpClient client, JsonElement order, string status)
    {
        string[] steps = status switch
        {
            P => [],
            IP => [IP],
            R => [IP, R],
            D => [IP, R, D],
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };
        foreach (var step in steps)
        {
            order = await ChangeStatusAsync(client, order, step);
        }

        return order;
    }

    private static async Task<JsonElement> ChangeStatusAsync(HttpClient client, JsonElement order, string status)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/orders/{Id(order)}/status", new { status, version = Version(order) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<HttpResponseMessage> SendKeyedAsync(HttpClient client, HttpMethod method, string path, object body, Guid? idempotencyKey)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        return await SendRawAsync(client, method, path, body, idempotencyKey?.ToString(), token);
    }

    private static async Task<HttpResponseMessage> SendRawAsync(HttpClient client, HttpMethod method, string path, object body, string? idempotencyKey, string token)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, body.GetType()) };
        request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static void DisposeAll(IEnumerable<HttpResponseMessage> responses)
    {
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    private static async Task<Guid> CreateCustomerAsync(HttpClient client, string name)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/customers", new { name, defaultCurrency = "ALL" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateDentistAsync(HttpClient client, Guid customerId, string fullName)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/customers/{customerId}/dentists", new { fullName });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateProductAsync(HttpClient client, string code)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/products", new { code, name = "Produkt " + code, unit = "copë" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task SetStandardPricesAsync(HttpClient client, Guid productId, decimal? all, decimal? eur)
    {
        var version = (await GetJsonAsync(client, $"/api/products/{productId}")).GetProperty("version").GetUInt32();
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/products/{productId}/prices", new { all, eur, version });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task CreateCustomerPriceAsync(HttpClient client, Guid customerId, Guid productId, string currency, decimal amount)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/customers/{customerId}/prices", new { productId, currency, amount });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>
    /// Holds the order rows locked while the requests run, so each one waits for them; releasing the lock
    /// lets them proceed one after another.
    /// </summary>
    private async Task<HttpResponseMessage[]> RaceAsync(IReadOnlyList<Guid> orderIds, params Func<Task<HttpResponseMessage>>[] requests)
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        Task<HttpResponseMessage[]> all;
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            var ids = string.Join(", ", orderIds.Select(id => $"'{id}'"));
            await using (var command = new NpgsqlCommand($"SELECT 1 FROM orders.orders WHERE \"Id\" IN ({ids}) ORDER BY \"Id\" FOR UPDATE", connection, transaction))
            {
                await command.ExecuteScalarAsync();
            }

            all = Task.WhenAll(requests.Select(request => request()));
            await WaitForLockWaitsAsync(requests.Length);
            await transaction.RollbackAsync();
        }

        return await all;
    }

    /// <summary>Waits until <paramref name="count"/> sessions of this database wait for a lock.</summary>
    private async Task WaitForLockWaitsAsync(int count)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (await Database.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") >= count)
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("The requests never waited for the order rows.");
    }
}
