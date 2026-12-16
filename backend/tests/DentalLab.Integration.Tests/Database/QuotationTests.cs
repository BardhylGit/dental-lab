using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Application.Documents;
using DentalLab.Application.Identity;
using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using DentalLab.Infrastructure.Documents;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Quotations (T20) against real PostgreSQL and the real API: permissions and amount hiding, direct and
/// order-origin drafts, server-side pricing and snapshots, draft-only editing with optimistic concurrency,
/// idempotent transactional issuance (number, snapshot, Pending PDF, audit), PDF generation after the
/// commit and its failure recovery, cancellation, filters, restricting foreign keys and privacy.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed partial class QuotationTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private const string PatientMarker = "PAC-QT-5519";

    private static int Year => BusinessCalendar.Today(TimeProvider.System).Year;

    private string DocumentsFolder => Path.Combine(DataRoot, "files", DocumentPdfStore.Folder);

    // ---- Permissions and amount hiding --------------------------------------------------------------------

    [Fact]
    public async Task EveryQuotationEndpointRequiresItsPermissions()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)));
        var id = Id(draft);
        var version = Version(draft);
        var orderId = Id(await CreateOrderAsync(admin, setup.CustomerId, Line(setup.CrownId, 1)));

        await CreateUserAsync("none", await CreateRoleAsync("Asgjë", Permissions.OrdersView, Permissions.PricesView));
        await CreateUserAsync("managerNoPrices", await CreateRoleAsync("Menaxher pa çmime", Permissions.QuotationsView, Permissions.QuotationsManage));
        await CreateUserAsync("managerNoOrders", await CreateRoleAsync("Menaxher pa porosi", Permissions.QuotationsView, Permissions.QuotationsManage, Permissions.PricesView));
        await CreateUserAsync("issuerNoPrices", await CreateRoleAsync("Lëshues pa çmime", Permissions.QuotationsView, Permissions.QuotationsIssue));
        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.QuotationsView, Permissions.PricesView));
        var none = await SignInAsync("none");
        var managerNoPrices = await SignInAsync("managerNoPrices");
        var managerNoOrders = await SignInAsync("managerNoOrders");
        var issuerNoPrices = await SignInAsync("issuerNoPrices");
        var viewer = await SignInAsync("viewer");

        using (var anonymous = await GetAsync(NewClient(), "/api/quotations"))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        foreach (var path in new[] { "/api/quotations", $"/api/quotations/{id}" })
        {
            using var forbidden = await GetAsync(none, path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        var forbiddenWrites = new (HttpClient Client, string Method, string Path, object Body)[]
        {
            (none, "POST", "/api/quotations", Direct(setup.CustomerId, Line(setup.CrownId, 1))),
            (managerNoPrices, "POST", "/api/quotations", Direct(setup.CustomerId, Line(setup.CrownId, 1))),
            (managerNoPrices, "PUT", $"/api/quotations/{id}/items", new { items = new[] { Line(setup.CrownId, 2) }, version }),
            (managerNoOrders, "POST", "/api/quotations/from-order", new { orderId }),
            (viewer, "PUT", $"/api/quotations/{id}", new { notes = "x", version }),
            (viewer, "POST", $"/api/quotations/{id}/issue", new { version }),
            (issuerNoPrices, "POST", $"/api/quotations/{id}/issue", new { version }),
            (viewer, "POST", $"/api/quotations/{id}/cancel", new { reason = "Jo", version }),
        };
        foreach (var (client, method, path, body) in forbiddenWrites)
        {
            using var response = await SendKeyedAsync(client, new HttpMethod(method), path, body, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM quotations.quotations"));
        Assert.Equal("Draft", await Database.ScalarAsync<string>("SELECT \"Status\" FROM quotations.quotations"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
    }

    [Fact]
    public async Task UsersWithoutPricesViewSeeQuotationsWithoutAmounts()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 3), Line(setup.ModelId, 1)));
        await CreateUserAsync("clerk", await CreateRoleAsync("Sportel", Permissions.QuotationsView, Permissions.QuotationsManage, Permissions.QuotationsCancel));
        var clerk = await SignInAsync("clerk");
        string[] amounts = ["39517", "118551", "122872"];

        foreach (var path in new[] { "/api/quotations", $"/api/quotations/{Id(draft)}" })
        {
            using var response = await GetAsync(clerk, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("\"prices\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"total\"", text, StringComparison.Ordinal);
            AssertContainsNone(text, amounts);
        }

        // Non-financial edits and cancelling work without Prices.View; the responses carry no amounts.
        using var update = await SendAsync(clerk, HttpMethod.Put, $"/api/quotations/{Id(draft)}", new { notes = "Shënim", version = Version(draft) });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = await JsonAsync(update);
        AssertContainsNone(updated.GetRawText(), amounts);
        using var cancel = await SendAsync(clerk, HttpMethod.Post, $"/api/quotations/{Id(draft)}/cancel", new { reason = "Nuk duhet", version = Version(updated) });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        AssertContainsNone(await cancel.Content.ReadAsStringAsync(), amounts);

        Assert.Equal(122872m, (await GetJsonAsync(admin, $"/api/quotations/{Id(draft)}")).GetProperty("total").GetDecimal());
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

        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId,
                Line(setup.CrownId, 2), Line(setup.ModelId, 3), Line(setup.BridgeId, 1), Line(setup.UnpricedId, 1, 1500))
            with { DentistId = dentistId, PatientReference = PatientMarker, ValidUntil = "2027-01-31", Notes = "Oferta" });

        Assert.Equal("Draft", draft.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("number").ValueKind);
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("issueDate").ValueKind);
        Assert.Equal("2027-01-31", draft.GetProperty("validUntil").GetString());
        Assert.Equal("Dr. Ilir", draft.GetProperty("dentist").GetProperty("name").GetString());
        var items = draft.GetProperty("items");
        AssertPrices(items[0], "39517", "35000", "35000", "Customer", "70000");
        AssertPrices(items[1], "4321", "4321", "4321", "Standard", "12963");
        AssertPrices(items[2], "null", "0", "0", "Customer", "0");
        AssertPrices(items[3], "null", "null", "1500", "Manual", "1500");
        Assert.Equal(84463m, draft.GetProperty("total").GetDecimal());
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'")); // drafts consume no number

        // EUR: line totals rounded away from zero at two decimals, then summed.
        var eur = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 3), Line(setup.UnpricedId, 7, 0.15m)) with { Currency = "EUR" });
        AssertPrices(eur.GetProperty("items")[0], "125.35", "125.35", "125.35", "Standard", "376.05");
        AssertPrices(eur.GetProperty("items")[1], "null", "null", "0.15", "Manual", "1.05");
        Assert.Equal(377.10m, eur.GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task DirectDraftsRejectMissingPricesUnauthorizedOverridesAndIneligibleParties()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var otherCustomer = await CreateCustomerAsync(admin, "Klinika Tjetër");
        var foreignDentist = await CreateDentistAsync(admin, otherCustomer, "Dr. Huaj");
        await CreateUserAsync("manager", await CreateRoleAsync("Menaxher", Permissions.QuotationsView, Permissions.QuotationsManage, Permissions.PricesView));
        var manager = await SignInAsync("manager");

        async Task ExpectAsync(HttpClient client, object body, HttpStatusCode status, string code)
        {
            using var response = await SendAsync(client, HttpMethod.Post, "/api/quotations", body);
            await ProblemDetailsAssert.IsProblemAsync(response, status, code);
        }

        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.UnpricedId, 1)), HttpStatusCode.Conflict, "price_missing");
        await ExpectAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)) with { Currency = "EUR" }, HttpStatusCode.Conflict, "price_missing"); // never converted
        await ExpectAsync(manager, Direct(setup.CustomerId, Line(setup.CrownId, 1, 100)), HttpStatusCode.Forbidden, "price_override_forbidden");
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

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM quotations.quotations"));
    }

    // ---- Quotations from orders ----------------------------------------------------------------------------

    [Fact]
    public async Task AQuotationFromAnOrderCopiesItsSnapshotsAndNeverChangesTheOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Ana");
        var order = await CreateOrderAsync(admin, setup.CustomerId, Line(setup.CrownId, 2, 30000), Line(setup.ModelId, 1)) ;
        var orderId = Id(order);
        using (var details = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{orderId}", new { dentistId, patientReference = PatientMarker, receivedDate = "2026-12-01", version = Version(order) }))
        {
            Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        }

        // Catalog prices change before the copy: the copy keeps the order's snapshots (no repricing).
        await SetStandardPricesAsync(admin, setup.CrownId, all: 50000, eur: 200);
        var orderBefore = (await GetJsonAsync(admin, $"/api/orders/{orderId}")).GetRawText();

        using var created = await SendAsync(admin, HttpMethod.Post, "/api/quotations/from-order", new { orderId, validUntil = "2027-02-01", notes = "Nga porosia" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var quotation = await JsonAsync(created);
        Assert.Equal(orderId, quotation.GetProperty("sourceOrder").GetProperty("id").GetGuid());
        Assert.Equal($"ORD-{Year}-00001", quotation.GetProperty("sourceOrder").GetProperty("number").GetString());
        Assert.Equal(setup.CustomerId, quotation.GetProperty("customer").GetProperty("id").GetGuid());
        Assert.Equal(dentistId, quotation.GetProperty("dentist").GetProperty("id").GetGuid());
        Assert.Equal(PatientMarker, quotation.GetProperty("patientReference").GetString());
        Assert.Equal("ALL", quotation.GetProperty("currency").GetString());
        AssertPrices(quotation.GetProperty("items")[0], "39517", "39517", "30000", "Manual", "60000");
        AssertPrices(quotation.GetProperty("items")[1], "4321", "4321", "4321", "Standard", "4321");
        Assert.Equal(64321m, quotation.GetProperty("total").GetDecimal());

        // Editing the quotation (lines, prices, details) and issuing it leave the order untouched.
        var items = quotation.GetProperty("items");
        using (var replace = await SendAsync(admin, HttpMethod.Put, $"/api/quotations/{Id(quotation)}/items", new
        {
            items = new object[] { new { id = items[0].GetProperty("id").GetGuid(), productId = setup.CrownId, quantity = 5, unitPrice = 28000m } },
            version = Version(quotation),
        }))
        {
            Assert.Equal(HttpStatusCode.OK, replace.StatusCode);
            quotation = await JsonAsync(replace);
        }

        await SetLaboratoryNameAsync();
        quotation = await IssueAsync(admin, quotation);
        Assert.Equal(orderBefore, (await GetJsonAsync(admin, $"/api/orders/{orderId}")).GetRawText());
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.order_items"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences WHERE \"DocumentType\" = 'ORD' AND \"LastNumber\" <> 1"));

        // The PDF snapshot carries the order number and the patient reference on its lines.
        var snapshot = await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs");
        Assert.Contains($"ORD-{Year}-00001", snapshot!, StringComparison.Ordinal);
        Assert.Contains(PatientMarker, snapshot!, StringComparison.Ordinal);

        // Unknown order → 400; an order with an inactive product can't be copied.
        using (var unknown = await SendAsync(admin, HttpMethod.Post, "/api/quotations/from-order", new { orderId = Guid.NewGuid() }))
        {
            await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.BadRequest, "validation_failed");
        }

        await Database.ExecuteAsync($"UPDATE catalog.products SET \"IsActive\" = false WHERE \"Id\" = '{setup.ModelId}'");
        using (var inactive = await SendAsync(admin, HttpMethod.Post, "/api/quotations/from-order", new { orderId }))
        {
            await ProblemDetailsAssert.IsProblemAsync(inactive, HttpStatusCode.Conflict, "product_inactive");
        }
    }

    // ---- Draft editing -------------------------------------------------------------------------------------

    [Fact]
    public async Task DraftsAreEditedWithVersionsAndExistingLinesAreNeverRepriced()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await CreateUserAsync("manager", await CreateRoleAsync("Menaxher", Permissions.QuotationsView, Permissions.QuotationsManage, Permissions.PricesView));
        var manager = await SignInAsync("manager");
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1), Line(setup.ModelId, 2)));
        var crownLine = draft.GetProperty("items")[0].GetProperty("id").GetGuid();
        var modelLine = draft.GetProperty("items")[1].GetProperty("id").GetGuid();

        // The catalog changes; the kept line keeps its snapshot, the new line gets today's price.
        await SetStandardPricesAsync(admin, setup.CrownId, all: 41000, eur: 130);
        using var replace = await SendAsync(manager, HttpMethod.Put, $"/api/quotations/{Id(draft)}/items", new
        {
            items = new object[] { new { id = crownLine, productId = setup.CrownId, quantity = 2 }, Line(setup.CrownId, 1) },
            version = Version(draft),
        });
        Assert.Equal(HttpStatusCode.OK, replace.StatusCode);
        var edited = await JsonAsync(replace);
        AssertPrices(edited.GetProperty("items")[0], "39517", "39517", "39517", "Standard", "79034");
        AssertPrices(edited.GetProperty("items")[1], "41000", "41000", "41000", "Standard", "41000");
        Assert.Equal(120034m, edited.GetProperty("total").GetDecimal());

        // A stale version, a manual price without Prices.Override and a foreign line are refused.
        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/quotations/{Id(draft)}", new { notes = "x", version = Version(draft) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        using (var manual = await SendAsync(manager, HttpMethod.Put, $"/api/quotations/{Id(draft)}/items", new
        {
            items = new object[] { new { id = crownLine, productId = setup.CrownId, quantity = 2, unitPrice = 1m } },
            version = Version(edited),
        }))
        {
            await ProblemDetailsAssert.IsProblemAsync(manual, HttpStatusCode.Forbidden, "price_override_forbidden");
        }

        using (var foreign = await SendAsync(admin, HttpMethod.Put, $"/api/quotations/{Id(draft)}/items", new
        {
            items = new object[] { new { id = modelLine, productId = setup.ModelId, quantity = 1 } }, // removed above
            version = Version(edited),
        }))
        {
            await ProblemDetailsAssert.IsProblemAsync(foreign, HttpStatusCode.BadRequest, "validation_failed");
        }

        // Unrelated detail edits keep every financial snapshot.
        using var details = await SendAsync(admin, HttpMethod.Put, $"/api/quotations/{Id(draft)}", new { patientReference = PatientMarker, validUntil = "2027-03-01", notes = "Ndryshuar", version = Version(edited) });
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        var afterDetails = await JsonAsync(details);
        Assert.Equal(edited.GetProperty("items").GetRawText(), afterDetails.GetProperty("items").GetRawText());
        Assert.Equal(120034m, afterDetails.GetProperty("total").GetDecimal());

        // Once issued, nothing can be edited.
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(admin, afterDetails);
        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/quotations/{Id(issued)}", new { notes = "Pas lëshimit", version = Version(issued) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(update, HttpStatusCode.Conflict, "quotation_not_editable");
        }

        using (var lines = await SendAsync(admin, HttpMethod.Put, $"/api/quotations/{Id(issued)}/items", new { items = new[] { Line(setup.CrownId, 1) }, version = Version(issued) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(lines, HttpStatusCode.Conflict, "quotation_not_editable");
        }

        Assert.Equal(issued.GetProperty("items").GetRawText(), (await GetJsonAsync(admin, $"/api/quotations/{Id(issued)}")).GetProperty("items").GetRawText());
    }

    // ---- Issuance ------------------------------------------------------------------------------------------

    [Fact]
    public async Task IssuingNumbersSnapshotsAuditsAndGeneratesThePdfAfterTheCommit()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 2), Line(setup.ModelId, 1)) with { PatientReference = PatientMarker, ValidUntil = "2027-01-15" });

        var issued = await IssueAsync(admin, draft);
        var number = $"QUO-{Year}-00001";
        Assert.Equal("Issued", issued.GetProperty("status").GetString());
        Assert.Equal(number, issued.GetProperty("number").GetString());
        Assert.Equal(BusinessCalendar.Today(TimeProvider.System).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), issued.GetProperty("issueDate").GetString());
        Assert.Equal(83355m, issued.GetProperty("total").GetDecimal());

        // Quotation, PDF row and audit entry committed together; the PDF file was generated after the commit.
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM documents.document_pdfs WHERE \"DocumentType\" = 'QUO' AND \"DocumentId\" = '{Id(issued)}' AND \"DocumentNumber\" = '{number}'"));
        Assert.Equal(await Database.ScalarAsync<Guid>("SELECT \"Id\" FROM documents.document_pdfs"), await Database.ScalarAsync<Guid>("SELECT \"PdfId\" FROM quotations.quotations"));
        var storedName = await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs");
        Assert.NotNull(storedName);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(DocumentsFolder, storedName!));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), await Database.ScalarAsync<string>("SELECT \"Sha256\" FROM documents.document_pdfs"));
        var text = Documents.PdfTestData.AllText(bytes);
        Assert.Contains(number, text, StringComparison.Ordinal);
        Assert.Contains("Totali (ALL) 83 355 ALL", text, StringComparison.Ordinal);
        Assert.Contains("Laboratori Testues", text, StringComparison.Ordinal);
        Assert.Contains("PREVENTIV", text, StringComparison.Ordinal);
        Assert.Equal(adminId, await Database.ScalarAsync<Guid>("SELECT \"IssuedByUserId\" FROM quotations.quotations"));

        var audit = await Database.ScalarAsync<string>("SELECT \"Changes\"::text FROM audit.entries WHERE \"Action\" = 'quotation.issued'");
        Assert.Contains(number, audit!, StringComparison.Ordinal);
        Assert.DoesNotContain(PatientMarker, audit!, StringComparison.Ordinal);
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{PatientMarker}%'"));

        // Issuing again (another key) is refused; numbers continue gap-free.
        using (var again = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(issued)}/issue", new { version = Version(issued) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(again, HttpStatusCode.Conflict, "quotation_transition_not_allowed");
        }

        var second = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1))));
        Assert.Equal($"QUO-{Year}-00002", second.GetProperty("number").GetString());
    }

    [Fact]
    public async Task IssuanceIsIdempotentAndConcurrentRequestsIssueOnce()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)));
        var key = Guid.NewGuid();

        // Eight concurrent requests with the same key: one issuance, every response the same quotation.
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            SendRawAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, key.ToString(), token)));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            foreach (var response in responses)
            {
                Assert.Equal($"QUO-{Year}-00001", (await JsonAsync(response)).GetProperty("number").GetString());
            }
        }
        finally
        {
            DisposeAll(responses);
        }

        // A later retry (stale version and issued status) still replays; the key elsewhere is refused.
        using (var retry = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, key))
        {
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            Assert.Equal($"QUO-{Year}-00001", (await JsonAsync(retry)).GetProperty("number").GetString());
        }

        var other = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));
        using (var reused = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(other)}/issue", new { version = Version(other) }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(reused, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        // Another user replaying the key is refused too (and needs the permissions first).
        var issuerRole = await CreateRoleAsync("Lëshues", Permissions.QuotationsView, Permissions.QuotationsIssue, Permissions.PricesView);
        await CreateUserAsync("issuer", issuerRole);
        var issuer = await SignInAsync("issuer");
        using (var foreign = await SendKeyedAsync(issuer, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(foreign, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        using (var revoke = await SetRolePermissionsAsync(admin, issuerRole, Permissions.QuotationsView))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }

        using (var revoked = await SendKeyedAsync(issuer, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(revoked, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'quotation.issued'"));

        // Concurrent requests with different keys: exactly one issues, the others conflict.
        var contested = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 2)));
        token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            SendRawAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(contested)}/issue", new { version = Version(contested) }, Guid.NewGuid().ToString(), token)));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.All(responses.Where(response => response.StatusCode != HttpStatusCode.OK), response => Assert.Equal(HttpStatusCode.Conflict, response.StatusCode));
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
    }

    [Fact]
    public async Task AFailedIssuanceConsumesNoNumberAndLeavesNoPdfOrAudit()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)));

        // No laboratory name yet: nothing can be issued.
        using (var incomplete = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(incomplete, HttpStatusCode.Conflict, "laboratory_settings_incomplete");
        }

        await SetLaboratoryNameAsync();
        await Database.ExecuteAsync($"UPDATE catalog.products SET \"IsActive\" = false WHERE \"Id\" = '{setup.CrownId}'");
        using (var inactiveProduct = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(inactiveProduct, HttpStatusCode.Conflict, "product_inactive");
        }

        await Database.ExecuteAsync($"UPDATE catalog.products SET \"IsActive\" = true WHERE \"Id\" = '{setup.CrownId}'");
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = false WHERE \"Id\" = '{setup.CustomerId}'");
        using (var inactiveCustomer = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(inactiveCustomer, HttpStatusCode.Conflict, "customer_inactive");
        }

        using (var stale = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) + 1 }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        using (var noKey = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, null))
        {
            await ProblemDetailsAssert.IsProblemAsync(noKey, HttpStatusCode.BadRequest, "validation_failed");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'quotation.issued'"));
        Assert.Equal("Draft", (await GetJsonAsync(admin, $"/api/quotations/{Id(draft)}")).GetProperty("status").GetString());

        // A rolled-back attempt leaves the sequence untouched, so the first committed issue is 00001.
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = true WHERE \"Id\" = '{setup.CustomerId}'");
        Assert.Equal($"QUO-{Year}-00001", (await IssueAsync(admin, draft)).GetProperty("number").GetString());
    }

    [Fact]
    public async Task APdfFailureNeverAffectsTheIssuedQuotationAndIsRetriedWithoutReissuing()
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
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)));
        var key = Guid.NewGuid();
        var issued = await IssueAsync(admin, draft, key);

        Assert.Equal("Issued", issued.GetProperty("status").GetString());
        Assert.Equal("render_failed", await Database.ScalarAsync<string>("SELECT \"LastFailure\" FROM documents.document_pdfs"));
        Assert.Null(await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs"));
        var snapshot = await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs");

        // A retry of the issue request replays; it neither renders nor issues again.
        using (var retry = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, key))
        {
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        }

        // The PDF is generated later (here on demand, as a download will) from the same snapshot and number.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var download = await scope.ServiceProvider.GetRequiredService<DocumentPdfService>().OpenAsync(DocumentTypes.Quotation, Id(issued), CancellationToken.None);
            Assert.NotNull(download);
            await download!.Content.DisposeAsync();
            Assert.Equal($"QUO-{Year}-00001.pdf", download.FileName);
        }

        Assert.NotNull(await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs"));
        Assert.Equal(snapshot, await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(issued.GetProperty("number").GetString(), (await GetJsonFromAsync(admin, $"/api/quotations/{Id(issued)}")).GetProperty("number").GetString());
    }

    [Fact]
    public async Task TheIssuedSnapshotIsIndependentOfLaterCustomerCatalogAndLaboratoryChanges()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 2))));
        var snapshot = await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs");
        var pdf = await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder)));

        await Database.ExecuteAsync($"UPDATE customers.customers SET \"Name\" = 'Emër i Ri' WHERE \"Id\" = '{setup.CustomerId}'");
        await Database.ExecuteAsync($"UPDATE catalog.products SET \"Name\" = 'Produkt i Ri' WHERE \"Id\" = '{setup.CrownId}'");
        await SetStandardPricesAsync(admin, setup.CrownId, all: 99000, eur: 300);
        await Database.ExecuteAsync("UPDATE settings.laboratory_settings SET \"Name\" = 'Laborator Tjetër', \"PrintPatientReferenceOnQuotations\" = false");

        Assert.Equal(snapshot, await Database.ScalarAsync<string>("SELECT \"Snapshot\"::text FROM documents.document_pdfs"));
        Assert.Equal(pdf, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder))));
        var after = await GetJsonAsync(admin, $"/api/quotations/{Id(issued)}");
        Assert.Equal(issued.GetProperty("items").GetRawText(), after.GetProperty("items").GetRawText());
        Assert.Equal(79034m, after.GetProperty("total").GetDecimal());
        Assert.Contains("Klinika Alfa", snapshot!, StringComparison.Ordinal);
        Assert.Contains("Laboratori Testues", snapshot!, StringComparison.Ordinal);
    }

    // ---- Cancellation --------------------------------------------------------------------------------------

    [Fact]
    public async Task CancellingKeepsTheNumberSnapshotsAndOriginalPdf()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1))));
        var file = Assert.Single(Directory.GetFiles(DocumentsFolder));
        var pdf = await File.ReadAllBytesAsync(file);
        var pdfRow = await Database.ScalarAsync<string>("SELECT row(\"StoredName\", \"Sha256\", \"SizeBytes\", \"Snapshot\")::text FROM documents.document_pdfs");

        using (var noReason = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(issued)}/cancel", new { reason = " ", version = Version(issued) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(noReason, HttpStatusCode.BadRequest, "validation_failed");
        }

        using (var stale = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(issued)}/cancel", new { reason = "Gabim", version = Version(issued) + 1 }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        using var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(issued)}/cancel", new { reason = "Klienti refuzoi", version = Version(issued) });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var cancelled = await JsonAsync(cancel);
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());
        Assert.Equal(issued.GetProperty("number").GetString(), cancelled.GetProperty("number").GetString());
        Assert.Equal(issued.GetProperty("items").GetRawText(), cancelled.GetProperty("items").GetRawText());
        Assert.Equal(pdf, await File.ReadAllBytesAsync(file));
        Assert.Equal(pdfRow, await Database.ScalarAsync<string>("SELECT row(\"StoredName\", \"Sha256\", \"SizeBytes\", \"Snapshot\")::text FROM documents.document_pdfs"));
        Assert.Contains("Klienti refuzoi", await Database.ScalarAsync<string>("SELECT \"Changes\"::text FROM audit.entries WHERE \"Action\" = 'quotation.cancelled'") ?? string.Empty, StringComparison.Ordinal);

        using (var again = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(issued)}/cancel", new { reason = "Përsëri", version = Version(cancelled) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(again, HttpStatusCode.Conflict, "quotation_transition_not_allowed");
        }

        // A cancelled draft never gets a number and can't be issued.
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));
        using var cancelDraft = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/cancel", new { reason = "Nuk duhet", version = Version(draft) });
        var cancelledDraft = await JsonAsync(cancelDraft);
        Assert.Equal(JsonValueKind.Null, cancelledDraft.GetProperty("number").ValueKind);
        using (var issue = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(cancelledDraft) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(issue, HttpStatusCode.Conflict, "quotation_transition_not_allowed");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'"));
    }

    // ---- Listing, integrity and privacy --------------------------------------------------------------------

    [Fact]
    public async Task QuotationsAreFilteredOnTheServerBeforePaging()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var other = await CreateCustomerAsync(admin, "Studio Beta");
        await SetLaboratoryNameAsync();
        var issued = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = PatientMarker }));
        await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { Currency = "EUR" });
        await CreateQuotationAsync(admin, Direct(other, Line(setup.ModelId, 1)));
        var today = BusinessCalendar.Today(TimeProvider.System).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        async Task<int> CountAsync(string query) => (await GetJsonAsync(admin, "/api/quotations" + query)).GetProperty("totalCount").GetInt32();

        Assert.Equal(3, await CountAsync(string.Empty));
        Assert.Equal(1, await CountAsync("?status=Issued"));
        Assert.Equal(2, await CountAsync("?status=Draft"));
        Assert.Equal(1, await CountAsync("?currency=EUR"));
        Assert.Equal(2, await CountAsync($"?customerId={setup.CustomerId}"));
        Assert.Equal(1, await CountAsync("?search=" + issued.GetProperty("number").GetString()));
        Assert.Equal(1, await CountAsync("?search=beta"));
        Assert.Equal(1, await CountAsync("?search=" + PatientMarker));
        Assert.Equal(1, await CountAsync($"?issueDateFrom={today}&issueDateTo={today}"));
        Assert.Equal(0, await CountAsync("?issueDateTo=2000-01-01"));

        var page = await GetJsonAsync(admin, "/api/quotations?page=2&pageSize=2");
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());

        foreach (var invalid in new[] { "?status=Accepted", "?currency=USD", "?issueDateFrom=2027-01-02&issueDateTo=2027-01-01" })
        {
            using var response = await GetAsync(admin, "/api/quotations" + invalid);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        }
    }

    [Fact]
    public async Task HistoricalReferencesAndTheIssuedNumberAreProtectedByTheDatabase()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var order = await CreateOrderAsync(admin, setup.CustomerId, Line(setup.ModelId, 1));
        using (var fromOrder = await SendAsync(admin, HttpMethod.Post, "/api/quotations/from-order", new { orderId = Id(order) }))
        {
            Assert.Equal(HttpStatusCode.Created, fromOrder.StatusCode);
        }

        var issued = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1))));

        foreach (var (sql, state) in new[]
        {
            ($"DELETE FROM catalog.products WHERE \"Id\" = '{setup.CrownId}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"DELETE FROM customers.customers WHERE \"Id\" = '{setup.CustomerId}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"UPDATE quotations.quotations SET \"Number\" = 'QUO-{Year}-00099' WHERE \"Id\" = '{Id(issued)}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"UPDATE quotations.quotations SET \"PdfId\" = NULL WHERE \"Id\" = '{Id(issued)}'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE quotations.quotations SET \"Status\" = 'Draft' WHERE \"Id\" = '{Id(issued)}'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE quotations.quotation_items SET \"LineTotal\" = 1 WHERE \"QuotationId\" = '{Id(issued)}'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE quotations.quotations SET \"Currency\" = 'EUR' WHERE \"SourceOrderId\" IS NOT NULL", PostgresErrorCodes.ForeignKeyViolation),
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(sql));
            Assert.Equal(state, exception.SqlState);
        }
    }

    [Fact]
    public async Task ThePatientReferenceNeverAppearsInErrorsLogsOrAuditValues()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();

        using (var tooLong = await SendAsync(admin, HttpMethod.Post, "/api/quotations", Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = PatientMarker + new string('Q', 100) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(tooLong, HttpStatusCode.BadRequest, "validation_failed");
            Assert.DoesNotContain(PatientMarker, await tooLong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var missing = await SendAsync(admin, HttpMethod.Post, "/api/quotations", Direct(setup.CustomerId, Line(setup.UnpricedId, 1)) with { PatientReference = PatientMarker }))
        {
            Assert.DoesNotContain(PatientMarker, await missing.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = PatientMarker });
        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/quotations/{Id(draft)}", new { patientReference = PatientMarker + "-2", version = Version(draft) }))
        {
            draft = await JsonAsync(update);
        }

        await IssueAsync(admin, draft);

        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{PatientMarker}%'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'quotation.updated' AND \"Changes\"::text LIKE '%patientReferenceChanged%'"));
        Assert.NotEmpty(Factory.Logs.Events);
        foreach (var logEvent in Factory.Logs.Events)
        {
            Assert.DoesNotContain(PatientMarker, logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.DoesNotContain(PatientMarker, string.Join(' ', logEvent.Properties.Values), StringComparison.Ordinal);
            Assert.DoesNotContain(PatientMarker, logEvent.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }

        // Issued and created amounts are audit values protected by Prices.View.
        await CreateUserAsync("auditor", await CreateRoleAsync("Auditor", Permissions.AuditView));
        var auditor = await SignInAsync("auditor");
        var entries = await GetJsonAsync(auditor, "/api/audit?action=quotation.issued");
        var changes = JsonDocument.Parse(entries.GetProperty("items")[0].GetProperty("changes").GetString()!).RootElement;
        Assert.True(changes.GetProperty("totalChanged").GetBoolean());
        Assert.StartsWith("QUO-", changes.GetProperty("number").GetString(), StringComparison.Ordinal);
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

    private sealed record QuotationBody(Guid CustomerId, Guid? DentistId, string Currency, string? PatientReference, string? ValidUntil, string? Notes, object[] Items);

    private static QuotationBody Direct(Guid customerId, params object[] items) => new(customerId, null, "ALL", null, null, null, items);

    private static object Line(Guid productId, int quantity, decimal? unitPrice = null) => new { productId, quantity, unitPrice };

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();

    private static uint Version(JsonElement element) => element.GetProperty("version").GetUInt32();

    private Task SetLaboratoryNameAsync() =>
        Database.ExecuteAsync("UPDATE settings.laboratory_settings SET \"Name\" = 'Laboratori Testues', \"PrintPatientReferenceOnQuotations\" = true");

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

    private static async Task<JsonElement> CreateQuotationAsync(HttpClient client, QuotationBody body)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/quotations", body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>Issues with the given idempotency key (a fresh one by default).</summary>
    private static async Task<JsonElement> IssueAsync(HttpClient client, JsonElement draft, Guid? key = null)
    {
        using var response = await SendKeyedAsync(client, HttpMethod.Post, $"/api/quotations/{Id(draft)}/issue", new { version = Version(draft) }, key ?? Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<JsonElement> CreateOrderAsync(HttpClient client, Guid customerId, params object[] items)
    {
        using var response = await SendKeyedAsync(client, HttpMethod.Post, "/api/orders", new { customerId, currency = "ALL", items }, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<JsonElement> GetJsonFromAsync(HttpClient client, string path)
    {
        using var response = await GetAsync(client, path);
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
