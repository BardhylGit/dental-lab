using System.Net;
using System.Text.Json;
using DentalLab.Application.Documents;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// T20 correction (no quotation from a cancelled order) and T21: one-time idempotent conversion of issued
/// direct quotations into orders with their snapshots, the cancellation guard, and the authorized download
/// of the original quotation PDF (including on-demand generation and the "unavailable" answer).
/// </summary>
public sealed partial class QuotationTests
{
    private static readonly int[] FrontTeeth = [11, 21];

    // ---- T20 correction: source-order eligibility ---------------------------------------------------------

    [Fact]
    public async Task AQuotationIsCopiedFromEveryOrderStatusExceptCancelled()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var order = await CreateOrderAsync(admin, setup.CustomerId, Line(setup.ModelId, 1));
        var copiedBefore = await CopyAsync(admin, Id(order), HttpStatusCode.Created);

        foreach (var status in new[] { "InProgress", "Ready", "Delivered" })
        {
            order = await ChangeOrderStatusAsync(admin, order, status);
            await CopyAsync(admin, Id(order), HttpStatusCode.Created);
        }

        // Reopened (Ready) and then cancelled: no new copies; earlier copies stay valid and issuable.
        using (var reopen = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(order)}/reopen", new { reason = "Korrigjim", version = Version(order) }))
        {
            order = await JsonAsync(reopen);
        }

        using (var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(order)}/cancel", new { reason = "Anuluar", version = Version(order) }))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        var quotationsBefore = await Database.ScalarAsync<long>("SELECT count(*) FROM quotations.quotations");
        using (var refused = await SendAsync(admin, HttpMethod.Post, "/api/quotations/from-order", new { orderId = Id(order) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, "quotation_source_order_cancelled");
        }

        Assert.Equal(quotationsBefore, await Database.ScalarAsync<long>("SELECT count(*) FROM quotations.quotations"));
        await SetLaboratoryNameAsync();
        Assert.Equal("Issued", (await IssueAsync(admin, copiedBefore)).GetProperty("status").GetString());
        Assert.Equal("Cancelled", (await GetJsonAsync(admin, $"/api/orders/{Id(order)}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AnOrderCancellationNeverSlipsPastTheCopyOfItsOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);

        // 1. A cancellation in progress: the copy waits for it and then sees the cancelled order.
        var first = await CreateOrderAsync(admin, setup.CustomerId, Line(setup.ModelId, 1));
        await using (var connection = await OpenAsync())
        await using (var cancelling = await connection.BeginTransactionAsync())
        {
            await ExecuteAsync(connection, cancelling, $"UPDATE orders.orders SET \"Status\" = 'Cancelled' WHERE \"Id\" = '{Id(first)}'");
            var copy = SendAsync(admin, HttpMethod.Post, "/api/quotations/from-order", new { orderId = Id(first) });
            await AssertWaitingAsync(copy);
            await cancelling.CommitAsync();
            using var refused = await copy;
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, "quotation_source_order_cancelled");
        }

        // 2. A copy in progress (paused on the customer lock): the cancellation waits for it, and the copy stays valid.
        var second = await CreateOrderAsync(admin, setup.CustomerId, Line(setup.ModelId, 2));
        Task<HttpResponseMessage> copying;
        Task<HttpResponseMessage> cancellation;
        await using (var connection = await OpenAsync())
        await using (var customerLock = await connection.BeginTransactionAsync())
        {
            await ExecuteAsync(connection, customerLock, $"SELECT 1 FROM customers.customers WHERE \"Id\" = '{setup.CustomerId}' FOR UPDATE");
            copying = SendAsync(admin, HttpMethod.Post, "/api/quotations/from-order", new { orderId = Id(second) });
            await AssertWaitingAsync(copying);
            await WaitForLockAsync("orders");
            cancellation = SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(second)}/cancel", new { reason = "Anuluar", version = Version(second) });
            await AssertWaitingAsync(cancellation);
            await customerLock.RollbackAsync();
        }

        using (var copied = await copying)
        using (var cancelled = await cancellation)
        {
            Assert.Equal(HttpStatusCode.Created, copied.StatusCode);
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            var quotation = await JsonAsync(copied);
            Assert.Equal(Id(second), quotation.GetProperty("sourceOrder").GetProperty("id").GetGuid());
            Assert.Equal("Draft", (await GetJsonAsync(admin, $"/api/quotations/{Id(quotation)}")).GetProperty("status").GetString());
        }
    }

    // ---- T21: conversion ----------------------------------------------------------------------------------

    [Fact]
    public async Task AnIssuedDirectQuotationBecomesOnePendingOrderWithItsSnapshots()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Ana");
        await CreateCustomerPriceAsync(admin, setup.CustomerId, setup.CrownId, "ALL", 35000);
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId,
                new { productId = setup.CrownId, teeth = FrontTeeth, shade = "A2" },
                new { productId = setup.ModelId, quantity = 1, arch = "Upper" },
                Line(setup.UnpricedId, 3, 1500))
            with { DentistId = dentistId, PatientReference = PatientMarker, ValidUntil = "2020-01-31", Notes = "Oferta" }); // ValidUntil already passed
        var quotation = await IssueAsync(admin, draft);
        var pdfRow = await PdfRowAsync();

        // The catalog changes afterwards; a converter without Prices.Override copies the manual price anyway.
        await SetStandardPricesAsync(admin, setup.CrownId, all: 50000, eur: 200);
        await Database.ExecuteAsync($"UPDATE catalog.customer_prices SET \"Amount\" = 1 WHERE \"ProductId\" = '{setup.CrownId}'");
        await CreateUserAsync("clerk", await CreateRoleAsync("Pranues", Permissions.OrdersCreate, Permissions.OrdersView, Permissions.QuotationsView, Permissions.PricesView));
        var clerk = await SignInAsync("clerk");

        using var converted = await SendKeyedAsync(clerk, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/convert-to-order", new { version = Version(quotation) }, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, converted.StatusCode);
        var order = await JsonAsync(converted);
        Assert.EndsWith($"/api/orders/{Id(order)}", converted.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal($"ORD-{Year}-00001", order.GetProperty("number").GetString());
        Assert.Equal("Pending", order.GetProperty("status").GetString());
        Assert.Equal(setup.CustomerId, order.GetProperty("customer").GetProperty("id").GetGuid());
        Assert.Equal(dentistId, order.GetProperty("dentist").GetProperty("id").GetGuid());
        Assert.Equal(PatientMarker, order.GetProperty("patientReference").GetString());
        Assert.Equal("ALL", order.GetProperty("currency").GetString());
        Assert.Equal(JsonValueKind.Null, order.GetProperty("dueDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, order.GetProperty("notes").ValueKind);
        Assert.Equal(0, order.GetProperty("assignees").GetArrayLength());
        Assert.Equal(quotation.GetProperty("total").GetDecimal(), order.GetProperty("total").GetDecimal());
        Assert.Equal(78821m, order.GetProperty("total").GetDecimal()); // 2 × 35000 + 4321 + 3 × 1500, not repriced
        Assert.Equal(WithoutIds(quotation.GetProperty("items")), WithoutIds(order.GetProperty("items")));

        // The quotation stays Issued and unchanged, now showing the order; its PDF row is untouched.
        var after = await GetJsonAsync(admin, $"/api/quotations/{Id(quotation)}");
        Assert.Equal("Issued", after.GetProperty("status").GetString());
        Assert.Equal(Version(quotation), Version(after));
        Assert.Equal(quotation.GetProperty("items").GetRawText(), after.GetProperty("items").GetRawText());
        Assert.Equal(Id(order), after.GetProperty("convertedOrder").GetProperty("id").GetGuid());
        Assert.Equal($"ORD-{Year}-00001", after.GetProperty("convertedOrder").GetProperty("number").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("sourceOrder").ValueKind);
        Assert.Equal(pdfRow, await PdfRowAsync());
        var listed = (await GetJsonAsync(admin, "/api/quotations")).GetProperty("items")[0];
        Assert.Equal(Id(order), listed.GetProperty("convertedOrder").GetProperty("id").GetGuid());

        // Audit: both entries in the conversion's transaction, without the patient reference.
        var conversionAudit = await Database.ScalarAsync<string>("SELECT \"Changes\"::text FROM audit.entries WHERE \"Action\" = 'quotation.converted'");
        Assert.Contains($"ORD-{Year}-00001", conversionAudit!, StringComparison.Ordinal);
        Assert.Contains(quotation.GetProperty("number").GetString()!, conversionAudit!, StringComparison.Ordinal);
        var orderAudit = await Database.ScalarAsync<string>($"SELECT \"Changes\"::text FROM audit.entries WHERE \"Action\" = 'order.created' AND \"EntityId\" = '{Id(order)}'");
        Assert.Contains(quotation.GetProperty("number").GetString()!, orderAudit!, StringComparison.Ordinal);
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{PatientMarker}%'"));

        // Once only: another key, cancelling the quotation, and even after the order was cancelled.
        using (var again = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/convert-to-order", new { version = Version(quotation) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(again, HttpStatusCode.Conflict, "quotation_already_converted");
        }

        using (var cancelQuotation = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/cancel", new { reason = "Jo", version = Version(quotation) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(cancelQuotation, HttpStatusCode.Conflict, "quotation_already_converted");
        }

        using (var cancelOrder = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(order)}/cancel", new { reason = "Klienti hoqi dorë", version = Version(order) }))
        {
            Assert.Equal(HttpStatusCode.OK, cancelOrder.StatusCode);
        }

        using (var reconvert = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/convert-to-order", new { version = Version(quotation) }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(reconvert, HttpStatusCode.Conflict, "quotation_already_converted");
        }

        using (var cancelLater = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/cancel", new { reason = "Jo", version = Version(quotation) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(cancelLater, HttpStatusCode.Conflict, "quotation_already_converted");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'quotation.converted'"));
    }

    [Fact]
    public async Task OnlyIssuedDirectQuotationsAreConvertedAndOnlyByAuthorizedCallers()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();

        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));
        var cancelledIssued = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1))));
        using (var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(cancelledIssued)}/cancel", new { reason = "Jo", version = Version(cancelledIssued) }))
        {
            cancelledIssued = await JsonAsync(cancel);
        }

        var sourceOrder = await CreateOrderAsync(admin, setup.CustomerId, Line(setup.ModelId, 1));
        var fromOrder = await IssueAsync(admin, await CopyAsync(admin, Id(sourceOrder), HttpStatusCode.Created));
        var issued = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1))));
        var ordersBefore = await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders");

        foreach (var (quotation, code) in new[] { (draft, "quotation_transition_not_allowed"), (cancelledIssued, "quotation_transition_not_allowed"), (fromOrder, "quotation_created_from_order") })
        {
            using var refused = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/convert-to-order", new { version = Version(quotation) }, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, code);
        }

        await CreateUserAsync("noOrders", await CreateRoleAsync("Pa porosi", Permissions.QuotationsView, Permissions.QuotationsManage, Permissions.QuotationsIssue, Permissions.PricesView, Permissions.OrdersView));
        await CreateUserAsync("noPrices", await CreateRoleAsync("Pa çmime", Permissions.QuotationsView, Permissions.OrdersCreate, Permissions.OrdersView));
        await CreateUserAsync("noQuotations", await CreateRoleAsync("Pa preventivë", Permissions.OrdersCreate, Permissions.OrdersView, Permissions.PricesView));
        foreach (var userName in new[] { "noOrders", "noPrices", "noQuotations" })
        {
            using var forbidden = await SendKeyedAsync(await SignInAsync(userName), HttpMethod.Post, $"/api/quotations/{Id(issued)}/convert-to-order", new { version = Version(issued) }, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        using (var noKey = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(issued)}/convert-to-order", new { version = Version(issued) }, null))
        {
            await ProblemDetailsAssert.IsProblemAsync(noKey, HttpStatusCode.BadRequest, "validation_failed");
        }

        using (var stale = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(issued)}/convert-to-order", new { version = Version(issued) + 1 }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        using (var unknown = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Guid.NewGuid()}/convert-to-order", new { version = 1 }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.NotFound, "not_found");
        }

        Assert.Equal(ordersBefore, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'quotation.converted'"));
    }

    [Fact]
    public async Task ConversionIsIdempotentAndConcurrentRequestsCreateOneOrder()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var quotation = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1))));
        var path = $"/api/quotations/{Id(quotation)}/convert-to-order";
        var key = Guid.NewGuid();

        // Eight concurrent requests with one key: one order, the same answer for all.
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SendRawAsync(admin, HttpMethod.Post, path, new { version = Version(quotation) }, key.ToString(), token)));
        Guid orderId;
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            var ids = new HashSet<Guid>();
            foreach (var response in responses)
            {
                ids.Add(Id(await JsonAsync(response)));
            }

            orderId = Assert.Single(ids);
        }
        finally
        {
            DisposeAll(responses);
        }

        // A later retry replays (before the "already converted" check); the key elsewhere is refused.
        using (var retry = await SendKeyedAsync(admin, HttpMethod.Post, path, new { version = Version(quotation) }, key))
        {
            Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
            Assert.Equal(orderId, Id(await JsonAsync(retry)));
        }

        var other = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1))));
        using (var reused = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(other)}/convert-to-order", new { version = Version(other) }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(reused, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        using (var asOrderCreation = await SendKeyedAsync(admin, HttpMethod.Post, "/api/orders", new { customerId = setup.CustomerId, currency = "ALL", items = new[] { Line(setup.ModelId, 1) } }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(asOrderCreation, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        // Another user with the key: refused; after losing the permission: 403 before any replay.
        var converterRole = await CreateRoleAsync("Konvertues", Permissions.OrdersCreate, Permissions.QuotationsView, Permissions.PricesView);
        await CreateUserAsync("converter", converterRole);
        var converter = await SignInAsync("converter");
        using (var foreign = await SendKeyedAsync(converter, HttpMethod.Post, path, new { version = Version(quotation) }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(foreign, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        using (var revoke = await SetRolePermissionsAsync(admin, converterRole, Permissions.QuotationsView))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }

        using (var revoked = await SendKeyedAsync(converter, HttpMethod.Post, path, new { version = Version(quotation) }, key))
        {
            await ProblemDetailsAssert.IsProblemAsync(revoked, HttpStatusCode.Forbidden, "forbidden");
        }

        // Six concurrent requests with different keys: exactly one order.
        token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            SendRawAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(other)}/convert-to-order", new { version = Version(other) }, Guid.NewGuid().ToString(), token)));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
            foreach (var response in responses.Where(response => response.StatusCode != HttpStatusCode.Created))
            {
                await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "quotation_already_converted");
            }
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'ORD'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'quotation.converted'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.created'"));
    }

    [Fact]
    public async Task ConversionAndCancellationNeverBothSucceed()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();

        for (var round = 0; round < 4; round++)
        {
            var quotation = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1))));
            var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
            var convert = SendRawAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/convert-to-order", new { version = Version(quotation) }, Guid.NewGuid().ToString(), token);
            var cancel = SendRawAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/cancel", new { reason = "Gara", version = Version(quotation) }, null, token);
            using var converted = await convert;
            using var cancelled = await cancel;

            var after = await GetJsonAsync(admin, $"/api/quotations/{Id(quotation)}");
            if (converted.StatusCode == HttpStatusCode.Created)
            {
                await ProblemDetailsAssert.IsProblemAsync(cancelled, HttpStatusCode.Conflict, "quotation_already_converted");
                Assert.Equal("Issued", after.GetProperty("status").GetString());
                Assert.Equal(JsonValueKind.Object, after.GetProperty("convertedOrder").ValueKind);
            }
            else
            {
                // The cancellation committed first and changed the version the conversion was based on.
                Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
                await ProblemDetailsAssert.IsProblemAsync(converted, HttpStatusCode.Conflict, "concurrency_conflict");
                Assert.Equal("Cancelled", after.GetProperty("status").GetString());
                Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM orders.orders WHERE \"SourceQuotationId\" = '{Id(quotation)}'"));
            }
        }
    }

    [Fact]
    public async Task AFailedConversionLeavesNoOrderNumberOrAuditAndEligibilityRacesAreSeen()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Joaktiv");
        var quotation = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1), Line(setup.ModelId, 1)) with { DentistId = dentistId }));
        var path = $"/api/quotations/{Id(quotation)}/convert-to-order";

        async Task ExpectAsync(string code)
        {
            using var refused = await SendKeyedAsync(admin, HttpMethod.Post, path, new { version = Version(quotation) }, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, code);
        }

        await Database.ExecuteAsync($"UPDATE customers.dentists SET \"IsActive\" = false WHERE \"Id\" = '{dentistId}'");
        await ExpectAsync("dentist_inactive");
        await Database.ExecuteAsync($"UPDATE customers.dentists SET \"IsActive\" = true WHERE \"Id\" = '{dentistId}'");
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = false WHERE \"Id\" = '{setup.CustomerId}'");
        await ExpectAsync("customer_inactive");
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = true WHERE \"Id\" = '{setup.CustomerId}'");

        // A product deactivation in progress: the conversion waits for it and is then refused.
        await using (var connection = await OpenAsync())
        await using (var deactivating = await connection.BeginTransactionAsync())
        {
            await ExecuteAsync(connection, deactivating, $"UPDATE catalog.products SET \"IsActive\" = false WHERE \"Id\" = '{setup.ModelId}'");
            var conversion = SendKeyedAsync(admin, HttpMethod.Post, path, new { version = Version(quotation) }, Guid.NewGuid());
            await AssertWaitingAsync(conversion);
            await deactivating.CommitAsync();
            using var refused = await conversion;
            await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, "product_inactive");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences WHERE \"DocumentType\" = 'ORD'"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" IN ('quotation.converted', 'order.created')"));
        Assert.Equal(JsonValueKind.Null, (await GetJsonAsync(admin, $"/api/quotations/{Id(quotation)}")).GetProperty("convertedOrder").ValueKind);

        // The rolled-back attempts consumed nothing: the first committed order is 00001.
        await Database.ExecuteAsync($"UPDATE catalog.products SET \"IsActive\" = true WHERE \"Id\" = '{setup.ModelId}'");
        using var converted = await SendKeyedAsync(admin, HttpMethod.Post, path, new { version = Version(quotation) }, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, converted.StatusCode);
        Assert.Equal($"ORD-{Year}-00001", (await JsonAsync(converted)).GetProperty("number").GetString());
    }

    [Fact]
    public async Task TheConversionLinkAndHistoryAreProtectedByTheDatabase()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var quotation = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1))));
        var eurQuotation = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { Currency = "EUR" }));
        using (var converted = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/convert-to-order", new { version = Version(quotation) }, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Created, converted.StatusCode);
        }

        var otherOrder = await CreateOrderAsync(admin, setup.CustomerId, Line(setup.ModelId, 1));

        foreach (var (sql, state) in new[]
        {
            ($"DELETE FROM quotations.quotations WHERE \"Id\" = '{Id(quotation)}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"UPDATE orders.orders SET \"SourceQuotationId\" = '{Guid.NewGuid()}' WHERE \"SourceQuotationId\" IS NOT NULL", PostgresErrorCodes.ForeignKeyViolation),
            ($"UPDATE orders.orders SET \"SourceQuotationId\" = '{Id(quotation)}' WHERE \"Id\" = '{Id(otherOrder)}'", PostgresErrorCodes.UniqueViolation),
            ($"UPDATE orders.orders SET \"SourceQuotationId\" = '{Id(eurQuotation)}' WHERE \"Id\" = '{Id(otherOrder)}'", PostgresErrorCodes.ForeignKeyViolation), // other currency
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(sql));
            Assert.Equal(state, exception.SqlState);
        }
    }

    // ---- T21: PDF download --------------------------------------------------------------------------------

    [Fact]
    public async Task TheOriginalPdfIsDownloadedOnlyWithQuotationAndPriceVisibility()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var draft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = PatientMarker });
        var issued = await IssueAsync(admin, draft);
        var file = await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder)));
        var path = $"/api/quotations/{Id(issued)}/pdf";

        using (var response = await GetAsync(admin, path))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
            Assert.Equal($"QUO-{Year}-00001.pdf", response.Content.Headers.ContentDisposition.FileNameStar ?? response.Content.Headers.ContentDisposition.FileName);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Equal(file, await response.Content.ReadAsByteArrayAsync());
        }

        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.QuotationsView));
        await CreateUserAsync("orders", await CreateRoleAsync("Porosi", Permissions.OrdersView, Permissions.PricesView));
        foreach (var userName in new[] { "viewer", "orders" })
        {
            using var forbidden = await GetAsync(await SignInAsync(userName), path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        using (var anonymous = await GetAsync(NewClient(), path))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var unknown = await GetAsync(admin, $"/api/quotations/{Guid.NewGuid()}/pdf"))
        {
            await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.NotFound, "not_found");
        }

        // A draft, and a cancelled draft, have no PDF; a cancelled issued quotation keeps its original.
        var otherDraft = await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 1)));
        using (var noPdf = await GetAsync(admin, $"/api/quotations/{Id(otherDraft)}/pdf"))
        {
            await ProblemDetailsAssert.IsProblemAsync(noPdf, HttpStatusCode.Conflict, "quotation_not_issued");
        }

        using (var cancelDraft = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(otherDraft)}/cancel", new { reason = "Jo", version = Version(otherDraft) }))
        using (var noPdf = await GetAsync(admin, $"/api/quotations/{Id(otherDraft)}/pdf"))
        {
            await ProblemDetailsAssert.IsProblemAsync(noPdf, HttpStatusCode.Conflict, "quotation_not_issued");
        }

        using (var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(issued)}/cancel", new { reason = "Jo", version = Version(issued) }))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        using (var afterCancel = await GetAsync(admin, path))
        {
            Assert.Equal(HttpStatusCode.OK, afterCancel.StatusCode);
            Assert.Equal(file, await afterCancel.Content.ReadAsByteArrayAsync());
        }

        Assert.Single(Directory.GetFiles(DocumentsFolder));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
    }

    [Fact]
    public async Task APendingPdfIsGeneratedOnDownloadOrReportedUnavailableWithoutAffectingTheQuotation()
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
        var quotation = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.CrownId, 2)) with { PatientReference = PatientMarker })); // rendering failure 1
        Assert.Null(await Database.ScalarAsync<string>("SELECT \"StoredName\" FROM documents.document_pdfs"));
        var path = $"/api/quotations/{Id(quotation)}/pdf";

        // The conversion doesn't depend on the PDF.
        using (var converted = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/convert-to-order", new { version = Version(quotation) }, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Created, converted.StatusCode);
        }

        // Another process holds the generation claim: no second attempt, a controlled 503.
        await Database.ExecuteAsync("UPDATE documents.document_pdfs SET \"ClaimToken\" = gen_random_uuid(), \"ClaimedUntil\" = now() + interval '5 minutes'");
        var attempts = await Database.ScalarAsync<int>("SELECT \"Attempts\" FROM documents.document_pdfs");
        using (var busy = await GetAsync(admin, path))
        {
            await ProblemDetailsAssert.IsProblemAsync(busy, HttpStatusCode.ServiceUnavailable, "document_pdf_unavailable");
            Assert.Equal("30", busy.Headers.GetValues("Retry-After").Single());
            AssertContainsNone(await busy.Content.ReadAsStringAsync(), [PatientMarker, DataRoot, ".pdf"]);
        }

        Assert.Equal(attempts, await Database.ScalarAsync<int>("SELECT \"Attempts\" FROM documents.document_pdfs"));

        // The claim expires; the on-demand attempt fails (failure 2): still a controlled 503, nothing changed.
        await Database.ExecuteAsync("UPDATE documents.document_pdfs SET \"ClaimToken\" = NULL, \"ClaimedUntil\" = NULL");
        using (var failed = await GetAsync(admin, path))
        {
            await ProblemDetailsAssert.IsProblemAsync(failed, HttpStatusCode.ServiceUnavailable, "document_pdf_unavailable");
        }

        // The next download generates the original from the stored snapshot.
        using (var generated = await GetAsync(admin, path))
        {
            Assert.Equal(HttpStatusCode.OK, generated.StatusCode);
            var bytes = await generated.Content.ReadAsByteArrayAsync();
            Assert.Contains($"QUO-{Year}-00001", Documents.PdfTestData.AllText(bytes), StringComparison.Ordinal);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(DocumentsFolder))));
        }

        var after = await GetJsonAsync(admin, $"/api/quotations/{Id(quotation)}");
        Assert.Equal("Issued", after.GetProperty("status").GetString());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_pdfs"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'QUO'"));

        foreach (var logEvent in factory.Logs.Events)
        {
            var text = logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + string.Join(' ', logEvent.Properties.Values) + logEvent.Exception;
            AssertContainsNone(text, [PatientMarker, DataRoot]);
        }
    }

    // ---- Helpers --------------------------------------------------------------------------------------------

    private static async Task<JsonElement> CopyAsync(HttpClient client, Guid orderId, HttpStatusCode expected)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/quotations/from-order", new { orderId });
        Assert.Equal(expected, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<JsonElement> ChangeOrderStatusAsync(HttpClient client, JsonElement order, string status)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/orders/{Id(order)}/status", new { status, version = Version(order) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private Task<string?> PdfRowAsync() =>
        Database.ScalarAsync<string>("SELECT row(\"Id\", \"DocumentNumber\", \"StoredName\", \"Sha256\", \"Snapshot\")::text FROM documents.document_pdfs");

    /// <summary>The lines without their ids (a converted order has new line ids, everything else equal).</summary>
    private static string WithoutIds(JsonElement items) =>
        JsonSerializer.Serialize(items.EnumerateArray().Select(item =>
            item.EnumerateObject().Where(property => property.Name != "id").ToDictionary(property => property.Name, property => property.Value.GetRawText())));

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Asserts the request is blocked (waiting for a row lock) rather than finished.</summary>
    private static async Task AssertWaitingAsync(Task<HttpResponseMessage> request)
    {
        await Task.WhenAny(request, Task.Delay(TimeSpan.FromMilliseconds(750)));
        Assert.False(request.IsCompleted, "The request should wait for the row lock.");
    }

    /// <summary>Waits until some session holds a row lock on a table of the schema (the paused request took its lock).</summary>
    private async Task WaitForLockAsync(string schema)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var locks = await Database.ScalarAsync<long>(
                $"SELECT count(*) FROM pg_locks l JOIN pg_class c ON c.oid = l.relation JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = '{schema}' AND l.mode = 'RowShareLock' AND l.granted");
            if (locks > 0)
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("No row lock was taken.");
    }
}
