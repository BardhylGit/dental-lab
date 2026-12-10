using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Persistence;
using DentalLab.Integration.Tests.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Orders, numbering and idempotent creation (T15) against real PostgreSQL: permissions and amount
/// hiding, server-side pricing and snapshots, eligibility with row locks, restricting foreign keys,
/// gap-free concurrent numbering, idempotency, optimistic concurrency, audit and patient-reference privacy.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class OrderTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private const string PatientMarker = "PAC-ZX-7731";

    /// <summary>Unsorted on purpose: lines store teeth sorted.</summary>
    private static readonly int[] CrownTeeth = [21, 11, 12];

    private static int Year => BusinessCalendar.Today(TimeProvider.System).Year;

    // ---- Permissions and amount hiding --------------------------------------------------------------------

    [Fact]
    public async Task EveryOrderEndpointRequiresItsPermissions()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 2)));
        var id = order.GetProperty("id").GetGuid();
        var version = order.GetProperty("version").GetUInt32();

        await CreateUserAsync("none", await CreateRoleAsync("Asgjë", Permissions.CustomersView, Permissions.PricesView));
        await CreateUserAsync("creatorNoPrices", await CreateRoleAsync("Krijues pa çmime", Permissions.OrdersView, Permissions.OrdersCreate));
        await CreateUserAsync("editorNoPrices", await CreateRoleAsync("Redaktues pa çmime", Permissions.OrdersView, Permissions.OrdersEdit));
        await CreateUserAsync("creator", await CreateRoleAsync("Krijues", Permissions.OrdersView, Permissions.OrdersCreate, Permissions.PricesView));
        var none = await SignInAsync("none");
        var creatorNoPrices = await SignInAsync("creatorNoPrices");
        var editorNoPrices = await SignInAsync("editorNoPrices");
        var creator = await SignInAsync("creator");

        using (var anonymous = await GetAsync(NewClient(), "/api/orders"))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        foreach (var path in new[] { "/api/orders", $"/api/orders/{id}" })
        {
            using var forbidden = await GetAsync(none, path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        var forbiddenWrites = new (HttpClient Client, HttpMethod Method, string Path, object Body)[]
        {
            (none, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 1))),
            (creatorNoPrices, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 1))),
            (creator, HttpMethod.Put, $"/api/orders/{id}", new { receivedDate = "2026-12-01", version }),
            (editorNoPrices, HttpMethod.Put, $"/api/orders/{id}/items", new { items = new[] { Line(setup.CrownId, 1) }, version }),
            (editorNoPrices, HttpMethod.Put, $"/api/orders/{id}/assignments", new { assigneeIds = Array.Empty<Guid>(), version }),
        };
        foreach (var (client, method, path, body) in forbiddenWrites)
        {
            using var response = await SendAsync(client, method, path, body, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
        }

        // Assigning employees on creation needs Orders.Assign as well.
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView));
        using (var assign = await SendAsync(creator, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 1)) with { AssigneeIds = [technician] }, Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(assign, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'order'"));
    }

    [Fact]
    public async Task UsersWithoutPricesViewWorkWithOrdersWithoutSeeingAmounts()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 3), Line(setup.ModelId, 1)));
        var id = order.GetProperty("id").GetGuid();
        await CreateUserAsync("clerk", await CreateRoleAsync("Sportel", Permissions.OrdersView, Permissions.OrdersEdit, Permissions.OrdersAssign));
        var clerk = await SignInAsync("clerk");
        string[] amounts = ["39517", "118551", "122872"];

        foreach (var path in new[] { "/api/orders", $"/api/orders/{id}", $"/api/orders?search={setup.CustomerName}" })
        {
            using var response = await GetAsync(clerk, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("\"prices\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"total\"", text, StringComparison.Ordinal);
            AssertContainsNone(text, amounts);
        }

        var detail = await GetJsonAsync(clerk, $"/api/orders/{id}");
        Assert.Equal(2, detail.GetProperty("items").GetArrayLength());
        Assert.Equal("KZ-01", detail.GetProperty("items")[0].GetProperty("productCode").GetString());

        // Non-financial edits work and their responses carry no amounts either.
        using var update = await SendAsync(clerk, HttpMethod.Put, $"/api/orders/{id}", new { receivedDate = "2026-12-01", notes = "Urgjent", version = detail.GetProperty("version").GetUInt32() });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        AssertContainsNone(await update.Content.ReadAsStringAsync(), amounts);

        // With Prices.View the same order shows its amounts.
        var full = await GetJsonAsync(admin, $"/api/orders/{id}");
        Assert.Equal(122872m, full.GetProperty("total").GetDecimal());
    }

    // ---- Creation, pricing and snapshots -------------------------------------------------------------------

    [Fact]
    public async Task AnOrderIsNumberedPricedByTheServerAndSnapshotted()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Arta");
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView), user => user.CanLogin = false);
        await CreateCustomerPriceAsync(admin, setup.CustomerId, setup.CrownId, "ALL", 35000);
        await CreateCustomerPriceAsync(admin, setup.CustomerId, setup.BridgeId, "ALL", 0);

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId,
                new { productId = setup.CrownId, teeth = CrownTeeth, arch = "Upper", shade = "A2", unitPrice = (decimal?)null, quantity = (int?)null },
                Line(setup.ModelId, 2),
                Line(setup.BridgeId, 4)) with
            {
                DentistId = dentistId,
                PatientReference = PatientMarker,
                DueDate = "2026-12-31",
                ReceivedDate = "2026-12-01",
                AssigneeIds = [technician],
            },
            Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await JsonAsync(response);
        var id = order.GetProperty("id").GetGuid();
        Assert.Equal($"/api/orders/{id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal($"ORD-{Year}-00001", order.GetProperty("number").GetString());
        Assert.Equal("Pending", order.GetProperty("status").GetString());
        Assert.Equal("ALL", order.GetProperty("currency").GetString());
        Assert.Equal(dentistId, order.GetProperty("dentist").GetProperty("id").GetGuid());
        Assert.Equal(PatientMarker, order.GetProperty("patientReference").GetString());
        Assert.Equal("2026-12-01", order.GetProperty("receivedDate").GetString());
        Assert.Equal(technician, order.GetProperty("assignees")[0].GetProperty("id").GetGuid());

        var items = order.GetProperty("items");
        // Teeth are sorted and the quantity defaults to their number; the customer price wins.
        var crown = items[0];
        Assert.Equal("[11,12,21]", crown.GetProperty("teeth").GetRawText());
        Assert.Equal(3, crown.GetProperty("quantity").GetInt32());
        Assert.Equal("Upper", crown.GetProperty("arch").GetString());
        AssertPrices(crown, standard: "39517", suggested: "35000", unit: "35000", source: "Customer", line: "105000");
        // A missing standard price stays null; an explicit customer zero is a real price.
        AssertPrices(items[1], standard: "4321", suggested: "4321", unit: "4321", source: "Standard", line: "8642");
        AssertPrices(items[2], standard: "null", suggested: "0", unit: "0", source: "Customer", line: "0");
        Assert.Equal("113642", order.GetProperty("total").GetRawText());

        // Stored: snapshot columns, server totals, the creator and one audit entry without the patient reference.
        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT o."Total" = 113642 AND o."CreatedByUserId" IS NOT NULL AND o."Status" = 'Pending'
               AND (SELECT count(*) FROM orders.order_items i WHERE i."OrderId" = o."Id") = 3
               AND (SELECT bool_and(i."Currency" = 'ALL' AND i."ProductName" LIKE 'Produkt %') FROM orders.order_items i WHERE i."OrderId" = o."Id")
            FROM orders.orders o
            """));
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "ActorUserId" = '{adminId}' AND "EntityId" = '{id}' AND "Changes"->>'number' = 'ORD-{Year}-00001'
               AND ("Changes"->>'total')::numeric = 113642 AND ("Changes"->>'itemCount')::int = 3 AND ("Changes"->>'assigneeCount')::int = 1
            FROM audit.entries WHERE "Action" = 'order.created'
            """));
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{PatientMarker}%'"));

        // Later price changes never touch the snapshot.
        await SetStandardPricesAsync(admin, setup.CrownId, all: 50000, eur: null);
        await Database.ExecuteAsync("UPDATE catalog.customer_prices SET \"Amount\" = 1");
        await Database.ExecuteAsync("UPDATE catalog.products SET \"Name\" = 'Emër i ri'");
        var reread = (await GetJsonAsync(admin, $"/api/orders/{id}")).GetProperty("items");
        AssertPrices(reread[0], standard: "39517", suggested: "35000", unit: "35000", source: "Customer", line: "105000");
        Assert.StartsWith("Produkt ", reread[0].GetProperty("productName").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EurOrdersUseEurPricesOnlyWithTwoDecimals()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);

        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 3)) with { Currency = "EUR" });

        // The customer's default currency (ALL) and the ALL price are never used; no conversion.
        AssertPrices(order.GetProperty("items")[0], standard: "125.35", suggested: "125.35", unit: "125.35", source: "Standard", line: "376.05");
        Assert.Equal("376.05", order.GetProperty("total").GetRawText());

        // The ALL-only bridge has no EUR price: never zero, never converted.
        using var missing = await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.BridgeId, 1)) with { Currency = "EUR" }, Guid.NewGuid());
        await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.Conflict, "price_missing");
    }

    [Fact]
    public async Task ManualPricesNeedPricesOverrideAndMissingPricesAreNeverZero()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await CreateUserAsync("creator", await CreateRoleAsync("Krijues", Permissions.OrdersView, Permissions.OrdersCreate, Permissions.PricesView));
        var creator = await SignInAsync("creator");

        using (var missing = await SendAsync(creator, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 1), Line(setup.UnpricedId, 1)), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.Conflict, "price_missing");
        }

        using (var unauthorized = await SendAsync(creator, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 1, unitPrice: 30000)), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(unauthorized, HttpStatusCode.Forbidden, "price_override_forbidden");
        }

        using (var offScale = await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 1), Line(setup.UnpricedId, 1, unitPrice: 10.5m)), Guid.NewGuid()))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(offScale, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(HasError(problem, "items[1].unitPrice"));
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences"));

        // An authorized manual price is allowed even without any configured price.
        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 1, unitPrice: 30000), Line(setup.UnpricedId, 2, unitPrice: 7000)));
        AssertPrices(order.GetProperty("items")[0], standard: "39517", suggested: "39517", unit: "30000", source: "Manual", line: "30000");
        AssertPrices(order.GetProperty("items")[1], standard: "null", suggested: "null", unit: "7000", source: "Manual", line: "14000");
        Assert.Equal($"ORD-{Year}-00001", order.GetProperty("number").GetString());
    }

    [Theory]
    [InlineData("USD", 1, "11", "currency")]
    [InlineData("ALL", 0, "11", "items[0].quantity")]
    [InlineData("ALL", -2, "11", "items[0].quantity")]
    [InlineData("ALL", 1, "51", "items[0].teeth")]
    [InlineData("ALL", 1, "11,11", "items[0].teeth")]
    public async Task InvalidOrdersAreRejectedWithoutSideEffects(string currency, int quantity, string teeth, string field)
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId,
            new { productId = setup.CrownId, quantity, teeth = teeth.Split(',').Select(int.Parse).ToArray() }) with { Currency = currency }, Guid.NewGuid());

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(HasError(problem, field), field);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
    }

    [Fact]
    public async Task CreationNeedsAUuidIdempotencyKey()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);

        foreach (var key in new[] { null, "abc", Guid.Empty.ToString() })
        {
            using var response = await SendRawAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 1)), key);
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(HasError(problem, "Idempotency-Key"));
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
    }

    // ---- Eligibility, locks and foreign keys ---------------------------------------------------------------

    [Fact]
    public async Task OnlyActiveCustomersDentistsProductsAndUsersAreUsed()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var other = await CreateCustomerAsync(admin, "Klinika Beta");
        var otherDentist = await CreateDentistAsync(admin, other, "Dr. Beta");
        var inactiveDentist = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Joaktiv");
        var inactiveCustomer = await CreateCustomerAsync(admin, "Klinika Joaktive");
        var inactiveUser = await CreateUserAsync("former", await CreateRoleAsync("Ish", Permissions.OrdersView), user => user.IsActive = false);
        await Database.ExecuteAsync($"UPDATE customers.dentists SET \"IsActive\" = false WHERE \"Id\" = '{inactiveDentist}'");
        await Database.ExecuteAsync($"UPDATE customers.customers SET \"IsActive\" = false WHERE \"Id\" = '{inactiveCustomer}'");
        await Database.ExecuteAsync($"UPDATE catalog.products SET \"IsActive\" = false WHERE \"Id\" = '{setup.ModelId}'");

        var cases = new (OrderBody Body, HttpStatusCode Status, string Code, string? Field)[]
        {
            (Order(Guid.NewGuid(), Line(setup.CrownId, 1)), HttpStatusCode.BadRequest, "validation_failed", "customerId"),
            (Order(inactiveCustomer, Line(setup.CrownId, 1)), HttpStatusCode.Conflict, "customer_inactive", null),
            (Order(setup.CustomerId, Line(setup.CrownId, 1)) with { DentistId = otherDentist }, HttpStatusCode.BadRequest, "validation_failed", "dentistId"),
            (Order(setup.CustomerId, Line(setup.CrownId, 1)) with { DentistId = inactiveDentist }, HttpStatusCode.Conflict, "dentist_inactive", null),
            (Order(setup.CustomerId, Line(setup.CrownId, 1), Line(Guid.NewGuid(), 1)), HttpStatusCode.BadRequest, "validation_failed", "items[1].productId"),
            (Order(setup.CustomerId, Line(setup.CrownId, 1), Line(setup.ModelId, 1)), HttpStatusCode.Conflict, "product_inactive", null),
            (Order(setup.CustomerId, Line(setup.CrownId, 1)) with { AssigneeIds = [Guid.NewGuid()] }, HttpStatusCode.BadRequest, "validation_failed", "assigneeIds"),
            (Order(setup.CustomerId, Line(setup.CrownId, 1)) with { AssigneeIds = [inactiveUser] }, HttpStatusCode.Conflict, "assignee_inactive", null),
        };
        foreach (var (body, status, code, field) in cases)
        {
            using var response = await SendAsync(admin, HttpMethod.Post, "/api/orders", body, Guid.NewGuid());
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, status, code);
            if (field is not null)
            {
                Assert.True(HasError(problem, field), field);
            }
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'order'"));
    }

    [Theory]
    [InlineData("customers.customers", "customer_inactive")]
    [InlineData("customers.dentists", "dentist_inactive")]
    [InlineData("catalog.products", "product_inactive")]
    [InlineData("identity.users", "assignee_inactive")]
    public async Task AConcurrentDeactivationIsSeenThroughTheRowLock(string table, string code)
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Arta");
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView), user => user.CanLogin = false);
        var rowId = table switch
        {
            "customers.customers" => setup.CustomerId,
            "customers.dentists" => dentistId,
            "catalog.products" => setup.CrownId,
            _ => technician,
        };

        // Another transaction deactivates the row but hasn't committed yet: the order waits on its row lock
        // and then sees the committed deactivation (a plain read would have used the old, active row).
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var deactivate = new NpgsqlCommand($"UPDATE {table} SET \"IsActive\" = false WHERE \"Id\" = '{rowId}'", connection, transaction))
        {
            await deactivate.ExecuteNonQueryAsync();
        }

        var body = Order(setup.CustomerId, Line(setup.CrownId, 1)) with { DentistId = dentistId, AssigneeIds = [technician] };
        var creation = SendAsync(admin, HttpMethod.Post, "/api/orders", body, Guid.NewGuid());
        await WaitForLockWaitAsync();
        Assert.False(creation.IsCompleted);
        await transaction.CommitAsync();

        using var response = await creation;
        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, code);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
    }

    [Fact]
    public async Task ReferencedCustomersDentistsProductsAndUsersCantBeDeleted()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var dentistId = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Arta");
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView));
        await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 1)) with { DentistId = dentistId, AssigneeIds = [technician] });

        foreach (var (path, code) in new[]
        {
            ($"/api/customers/{setup.CustomerId}", "customer_has_history"),
            ($"/api/customers/{setup.CustomerId}/dentists/{dentistId}", "dentist_has_history"),
            ($"/api/products/{setup.CrownId}", "product_has_history"),
        })
        {
            using var response = await SendAsync(admin, HttpMethod.Delete, path);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, code);
        }

        foreach (var (sql, state) in new[]
        {
            ($"DELETE FROM identity.users WHERE \"Id\" = '{technician}'", PostgresErrorCodes.ForeignKeyViolation),
            ($"DELETE FROM catalog.products WHERE \"Id\" = '{setup.CrownId}'", PostgresErrorCodes.ForeignKeyViolation),
            // One currency per order: a line in another currency can't reference the order.
            ("UPDATE orders.order_items SET \"Currency\" = 'EUR'", PostgresErrorCodes.ForeignKeyViolation),
            ("UPDATE orders.order_items SET \"Quantity\" = 0", PostgresErrorCodes.CheckViolation),
            ("UPDATE orders.order_items SET \"LineTotal\" = \"LineTotal\" + 1", PostgresErrorCodes.CheckViolation),
            ("UPDATE orders.order_items SET \"Teeth\" = ARRAY[51]", PostgresErrorCodes.CheckViolation),
            ("UPDATE orders.orders SET \"Number\" = 'X-1'", PostgresErrorCodes.CheckViolation),
            ($"UPDATE orders.orders SET \"CustomerId\" = '{await CreateCustomerAsync(admin, "Klinika Tjetër")}'", PostgresErrorCodes.ForeignKeyViolation),
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(sql));
            Assert.Equal(state, exception.SqlState);
        }
    }

    // ---- Numbering ------------------------------------------------------------------------------------------

    [Fact]
    public async Task ConcurrentOrdersGetUniqueGapFreeNumbers()
    {
        await CreateAdministratorAsync("admin");
        var clients = new List<HttpClient>();
        for (var index = 0; index < 4; index++)
        {
            clients.Add(await SignInAsync("admin"));
        }

        var setup = await SetUpAsync(clients[0]);
        var body = Order(setup.CustomerId, Line(setup.CrownId, 1));

        var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(index => SendAsync(clients[index % clients.Count], HttpMethod.Post, "/api/orders", body, Guid.NewGuid())));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        }
        finally
        {
            DisposeAll(responses);
        }

        var expected = string.Join(',', Enumerable.Range(1, 12).Select(number => $"ORD-{Year}-{number:D5}"));
        Assert.Equal(expected, await Database.ScalarAsync<string>("SELECT string_agg(\"Number\", ',' ORDER BY \"Number\") FROM orders.orders"));
        Assert.Equal(12L, await Database.ScalarAsync<long>($"SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'ORD' AND \"Year\" = {Year}"));
    }

    [Fact]
    public async Task SequencesAreIndependentPerTypeAndYearInitializeSafelyAndRollBackWithoutGaps()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await Database.ExecuteAsync($"INSERT INTO documents.document_sequences VALUES ('ORD', {Year - 1}, 500), ('QUO', {Year}, 7)");

        // A new year starts at 1; other types don't matter.
        Assert.Equal($"ORD-{Year}-00001", (await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 1)))).GetProperty("number").GetString());

        // Concurrent first allocations of a new type/year initialize one row and get distinct numbers.
        var invoices = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AllocateAsync(DocumentTypes.Invoice, commit: true)));
        Assert.Equal(Enumerable.Range(1, 8).Select(number => $"INV-{Year}-{number:D5}"), invoices.Order(StringComparer.Ordinal));

        // A rolled-back allocation consumes nothing.
        Assert.Equal($"QUO-{Year}-00008", await AllocateAsync(DocumentTypes.Quotation, commit: false));
        Assert.Equal($"QUO-{Year}-00008", await AllocateAsync(DocumentTypes.Quotation, commit: true));

        Assert.Equal(500L, await Database.ScalarAsync<long>($"SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'ORD' AND \"Year\" = {Year - 1}"));
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT \"LastNumber\" FROM documents.document_sequences WHERE \"DocumentType\" = 'ORD' AND \"Year\" = {Year}"));

        // Numbers are only given inside the document's transaction.
        await using var scope = Factory.Services.CreateAsyncScope();
        var allocator = scope.ServiceProvider.GetRequiredService<DocumentNumberAllocator>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => allocator.AllocateAsync(DocumentTypes.Order, CancellationToken.None));
        await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync("INSERT INTO documents.document_sequences VALUES ('POR', 2026, 1)"));
    }

    // ---- Idempotency ----------------------------------------------------------------------------------------

    [Fact]
    public async Task ARetryWithTheSameKeyReturnsTheOriginalOrder()
    {
        await CreateAdministratorAsync("admin");
        await CreateUserAsync("other", await CreateRoleAsync("Tjetër", Permissions.OrdersView, Permissions.OrdersCreate, Permissions.PricesView));
        var admin = await SignInAsync("admin");
        var other = await SignInAsync("other");
        var setup = await SetUpAsync(admin);
        var key = Guid.NewGuid();
        var body = Order(setup.CustomerId, Line(setup.CrownId, 2, unitPrice: 30000.00m));

        var first = await CreateOrderAsync(admin, body, key);
        // The same request again (an amount written differently is the same amount).
        using (var retry = await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 2, unitPrice: 30000m)), key))
        {
            Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
            var again = await JsonAsync(retry);
            Assert.Equal(first.GetProperty("id").GetGuid(), again.GetProperty("id").GetGuid());
            Assert.Equal(first.GetProperty("number").GetString(), again.GetProperty("number").GetString());
        }

        using (var changed = await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 3)), key))
        {
            await ProblemDetailsAssert.IsProblemAsync(changed, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        using (var otherUser = await SendAsync(other, HttpMethod.Post, "/api/orders", body, key))
        {
            var text = await otherUser.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Conflict, otherUser.StatusCode);
            Assert.Contains("idempotency_key_reused", text, StringComparison.Ordinal);
            Assert.DoesNotContain(first.GetProperty("number").GetString()!, text, StringComparison.Ordinal);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.created'"));
    }

    [Fact]
    public async Task ConcurrentDuplicatesCreateOneOrderAndConsumeOneNumber()
    {
        await CreateAdministratorAsync("admin");
        var clients = new List<HttpClient>();
        for (var index = 0; index < 3; index++)
        {
            clients.Add(await SignInAsync("admin"));
        }

        var setup = await SetUpAsync(clients[0]);
        var key = Guid.NewGuid();
        var body = Order(setup.CustomerId, Line(setup.CrownId, 1));

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(index => SendAsync(clients[index % clients.Count], HttpMethod.Post, "/api/orders", body, key)));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            var ids = new HashSet<Guid>();
            foreach (var response in responses)
            {
                ids.Add((await JsonAsync(response)).GetProperty("id").GetGuid());
            }

            Assert.Single(ids);
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.created'"));

        // The next order continues without a gap.
        Assert.Equal($"ORD-{Year}-00002", (await CreateOrderAsync(clients[0], body)).GetProperty("number").GetString());
    }

    // ---- Editing --------------------------------------------------------------------------------------------

    [Fact]
    public async Task DetailsAreEditedWithOptimisticConcurrencyAndAuditedWithoutThePatientReference()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var first = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Arta");
        var replacement = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Besa");
        var inactive = await CreateDentistAsync(admin, setup.CustomerId, "Dr. Joaktiv");
        await Database.ExecuteAsync($"UPDATE customers.dentists SET \"IsActive\" = false WHERE \"Id\" = '{inactive}'");
        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 1)) with { DentistId = first, ReceivedDate = "2026-12-01" });
        var id = order.GetProperty("id").GetGuid();
        var version = order.GetProperty("version").GetUInt32();

        using (var inactiveDentist = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{id}", new { dentistId = inactive, receivedDate = "2026-12-01", version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(inactiveDentist, HttpStatusCode.Conflict, "dentist_inactive");
        }

        // Unchanged values: no audit entry, but the version is still checked.
        using (var unchanged = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{id}", new { dentistId = first, receivedDate = "2026-12-01", version }))
        {
            Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
            version = (await JsonAsync(unchanged)).GetProperty("version").GetUInt32();
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.updated'"));

        var change = new { dentistId = replacement, patientReference = PatientMarker, receivedDate = "2026-12-02", dueDate = "2026-12-20", notes = "Ngjyrë e ndezur", version };
        var updates = await Task.WhenAll(
            SendAsync(admin, HttpMethod.Put, $"/api/orders/{id}", change),
            SendAsync(second, HttpMethod.Put, $"/api/orders/{id}", change with { notes = "Tjetër" }));
        try
        {
            Assert.Single(updates, response => response.StatusCode == HttpStatusCode.OK);
            var stale = Assert.Single(updates, response => response.StatusCode != HttpStatusCode.OK);
            var text = await stale.Content.ReadAsStringAsync();
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
            Assert.DoesNotContain(PatientMarker, text, StringComparison.Ordinal);
        }
        finally
        {
            DisposeAll(updates);
        }

        var updated = await GetJsonAsync(admin, $"/api/orders/{id}");
        Assert.Equal(replacement, updated.GetProperty("dentist").GetProperty("id").GetGuid());
        Assert.Equal(PatientMarker, updated.GetProperty("patientReference").GetString());
        Assert.Equal("2026-12-20", updated.GetProperty("dueDate").GetString());
        Assert.Equal("ALL", updated.GetProperty("currency").GetString());
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT count(*) = 1 AND bool_and("Changes"->'dentistId'->>'to' = '{replacement}' AND ("Changes"->>'patientReferenceChanged')::boolean
                AND ("Changes"->>'notesChanged')::boolean AND "Changes"->'receivedDate'->>'to' = '2026-12-02')
            FROM audit.entries WHERE "Action" = 'order.updated'
            """));
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Changes\"::text LIKE '%{PatientMarker}%'"));
    }

    [Fact]
    public async Task LinesAreReplacedKeepingTheirSnapshotsAndNewLinesArePricedNow()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await CreateUserAsync("editor", await CreateRoleAsync("Redaktues", Permissions.OrdersView, Permissions.OrdersEdit, Permissions.PricesView));
        var editor = await SignInAsync("editor");
        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 1), Line(setup.ModelId, 1)));
        var id = order.GetProperty("id").GetGuid();
        var crownLine = order.GetProperty("items")[0].GetProperty("id").GetGuid();
        var modelLine = order.GetProperty("items")[1].GetProperty("id").GetGuid();
        var version = order.GetProperty("version").GetUInt32();

        // The catalog changes; the crown is deactivated (existing lines may keep it).
        await SetStandardPricesAsync(admin, setup.CrownId, all: 50000, eur: null);
        await SetStandardPricesAsync(admin, setup.BridgeId, all: 20000, eur: null);
        await Database.ExecuteAsync($"UPDATE catalog.products SET \"IsActive\" = false WHERE \"Id\" = '{setup.CrownId}'");

        // Sending the lines back unchanged reprices nothing (the catalog price is now 50000) and audits nothing.
        using (var unchanged = await SendAsync(editor, HttpMethod.Put, $"/api/orders/{id}/items",
                   new { items = new object[] { LineWithId(crownLine, setup.CrownId, 1), LineWithId(modelLine, setup.ModelId, 1) }, version }))
        {
            Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
            var body = await JsonAsync(unchanged);
            AssertPrices(body.GetProperty("items")[0], standard: "39517", suggested: "39517", unit: "39517", source: "Standard", line: "39517");
            AssertPrices(body.GetProperty("items")[1], standard: "4321", suggested: "4321", unit: "4321", source: "Standard", line: "4321");
            Assert.Equal("43838", body.GetProperty("total").GetRawText());
            version = body.GetProperty("version").GetUInt32();
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.items_updated'"));

        using (var overrideForbidden = await SendAsync(editor, HttpMethod.Put, $"/api/orders/{id}/items",
                   new { items = new object[] { LineWithId(crownLine, setup.CrownId, 2, unitPrice: 1000) }, version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(overrideForbidden, HttpStatusCode.Forbidden, "price_override_forbidden");
        }

        using (var newInactive = await SendAsync(editor, HttpMethod.Put, $"/api/orders/{id}/items",
                   new { items = new object[] { Line(setup.CrownId, 1) }, version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(newInactive, HttpStatusCode.Conflict, "product_inactive");
        }

        using (var foreignLine = await SendAsync(editor, HttpMethod.Put, $"/api/orders/{id}/items",
                   new { items = new object[] { LineWithId(Guid.NewGuid(), setup.CrownId, 1) }, version }))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(foreignLine, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(HasError(problem, "items[0].id"));
        }

        // Quantity changes on the kept crown line (old price), the model line is removed, a bridge is added at today's price.
        using (var replaced = await SendAsync(editor, HttpMethod.Put, $"/api/orders/{id}/items",
                   new { items = new object[] { LineWithId(crownLine, setup.CrownId, 3, unitPrice: 39517), Line(setup.BridgeId, 2) }, version }))
        {
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
            var body = await JsonAsync(replaced);
            var items = body.GetProperty("items");
            Assert.Equal(2, items.GetArrayLength());
            Assert.Equal(crownLine, items[0].GetProperty("id").GetGuid());
            AssertPrices(items[0], standard: "39517", suggested: "39517", unit: "39517", source: "Standard", line: "118551");
            AssertPrices(items[1], standard: "20000", suggested: "20000", unit: "20000", source: "Standard", line: "40000");
            Assert.Equal("158551", body.GetProperty("total").GetRawText());
            version = body.GetProperty("version").GetUInt32();
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM orders.order_items WHERE \"Id\" = '{modelLine}'"));
        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT ("Changes"->>'addedCount')::int = 1 AND ("Changes"->>'removedCount')::int = 1 AND ("Changes"->>'changedCount')::int = 1
               AND ("Changes"->'total'->>'from')::numeric = 43838 AND ("Changes"->'total'->>'to')::numeric = 158551
            FROM audit.entries WHERE "Action" = 'order.items_updated'
            """));

        // An authorized manual price on an existing line.
        using (var manual = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{id}/items",
                   new { items = new object[] { LineWithId(crownLine, setup.CrownId, 3, unitPrice: 35000) }, version }))
        {
            Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
            var body = await JsonAsync(manual);
            AssertPrices(body.GetProperty("items")[0], standard: "39517", suggested: "39517", unit: "35000", source: "Manual", line: "105000");
            Assert.Equal("105000", body.GetProperty("total").GetRawText());
        }

        // A stale version is a conflict and changes nothing.
        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{id}/items", new { items = new object[] { Line(setup.BridgeId, 9) }, version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        Assert.Equal(105000m, await Database.ScalarAsync<decimal>("SELECT \"Total\" FROM orders.orders"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.items_updated'"));
    }

    [Fact]
    public async Task AssignmentsTakeActiveUsersIncludingUsersWithoutLogin()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var role = await CreateRoleAsync("Teknik", Permissions.OrdersView);
        var withoutLogin = await CreateUserAsync("noLogin", role, user => user.CanLogin = false);
        var colleague = await CreateUserAsync("colleague", role);
        var inactive = await CreateUserAsync("inactive", role, user => user.IsActive = false);
        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 1)) with { AssigneeIds = [colleague] });
        var id = order.GetProperty("id").GetGuid();
        var version = order.GetProperty("version").GetUInt32();

        using (var inactiveUser = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{id}/assignments", new { assigneeIds = new[] { colleague, inactive }, version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(inactiveUser, HttpStatusCode.Conflict, "assignee_inactive");
        }

        // The colleague is deactivated after being assigned: they may stay; a new user without login is added.
        await Database.ExecuteAsync($"UPDATE identity.users SET \"IsActive\" = false WHERE \"Id\" = '{colleague}'");
        using (var updated = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{id}/assignments", new { assigneeIds = new[] { colleague, withoutLogin }, version }))
        {
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            var assignees = (await JsonAsync(updated)).GetProperty("assignees").EnumerateArray().Select(user => user.GetProperty("id").GetGuid()).ToHashSet();
            Assert.True(assignees.SetEquals([colleague, withoutLogin]));
        }

        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "Changes"->'added'->>0 = '{withoutLogin}' AND jsonb_array_length("Changes"->'removed') = 0
            FROM audit.entries WHERE "Action" = 'order.assignments_updated'
            """));

        var filtered = await GetJsonAsync(admin, $"/api/orders?assigneeId={withoutLogin}");
        Assert.Equal(1, filtered.GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await GetJsonAsync(admin, $"/api/orders?assigneeId={inactive}")).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task OrdersAreListedNewestFirstAndFilteredByTheServer()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var beta = await CreateCustomerAsync(admin, "Klinika Beta");
        await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = "AB-1" });
        await CreateOrderAsync(admin, Order(beta, Line(setup.CrownId, 2)));

        var all = await GetJsonAsync(admin, "/api/orders?pageSize=1");
        Assert.Equal(2, all.GetProperty("totalCount").GetInt32());
        var newest = all.GetProperty("items")[0];
        Assert.Equal($"ORD-{Year}-00002", newest.GetProperty("number").GetString());
        Assert.Equal("Klinika Beta", newest.GetProperty("customer").GetProperty("name").GetString());
        Assert.Equal("79034", newest.GetProperty("total").GetRawText());

        Assert.Equal(1, (await GetJsonAsync(admin, $"/api/orders?customerId={beta}")).GetProperty("totalCount").GetInt32());
        Assert.Equal(1, (await GetJsonAsync(admin, "/api/orders?search=ab-1")).GetProperty("totalCount").GetInt32());
        Assert.Equal(1, (await GetJsonAsync(admin, $"/api/orders?search=ORD-{Year}-00001")).GetProperty("totalCount").GetInt32());
        Assert.Equal(2, (await GetJsonAsync(admin, "/api/orders?status=Pending")).GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await GetJsonAsync(admin, "/api/orders?status=Delivered")).GetProperty("totalCount").GetInt32());

        using var badStatus = await GetAsync(admin, "/api/orders?status=pending");
        await ProblemDetailsAssert.IsProblemAsync(badStatus, HttpStatusCode.BadRequest, "validation_failed");
        using var unknown = await GetAsync(admin, $"/api/orders/{Guid.NewGuid()}");
        await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.NotFound, "not_found");
    }

    // ---- Audit and privacy ----------------------------------------------------------------------------------

    [Fact]
    public async Task AuditViewAloneNeverRevealsOrderAmounts()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 3)));
        using (var replaced = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{order.GetProperty("id").GetGuid()}/items",
                   new { items = new object[] { LineWithId(order.GetProperty("items")[0].GetProperty("id").GetGuid(), setup.CrownId, 2) }, version = order.GetProperty("version").GetUInt32() }))
        {
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        }

        await CreateUserAsync("auditor", await CreateRoleAsync("Auditues", Permissions.AuditView));
        var auditor = await SignInAsync("auditor");

        using var response = await GetAsync(auditor, "/api/audit?entityType=order");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        AssertContainsNone(text, ["118551", "79034", "39517"]);
        var page = JsonDocument.Parse(text).RootElement;
        Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
        var created = page.GetProperty("items").EnumerateArray().Single(entry => entry.GetProperty("action").GetString() == "order.created");
        var changes = JsonDocument.Parse(created.GetProperty("changes").GetString()!).RootElement;
        Assert.Equal($"ORD-{Year}-00001", changes.GetProperty("number").GetString());
        Assert.True(changes.GetProperty("totalChanged").GetBoolean());

        var full = await GetJsonAsync(admin, "/api/audit?action=order.created");
        Assert.Contains("118551", full.GetProperty("items")[0].GetProperty("changes").GetString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThePatientReferenceNeverAppearsInErrorResponsesOrLogs()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var tooLong = PatientMarker + new string('Q', 100);
        var bodies = new HttpResponseMessage[]
        {
            await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = tooLong }, Guid.NewGuid()),
            await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.UnpricedId, 1)) with { PatientReference = PatientMarker }, Guid.NewGuid()),
            await SendAsync(admin, HttpMethod.Post, "/api/orders", Order(setup.CustomerId, Line(setup.CrownId, 0)) with { PatientReference = PatientMarker }, Guid.NewGuid()),
        };
        try
        {
            Assert.Equal(new[] { HttpStatusCode.BadRequest, HttpStatusCode.Conflict, HttpStatusCode.BadRequest }, bodies.Select(response => response.StatusCode));
            foreach (var response in bodies)
            {
                Assert.DoesNotContain(PatientMarker, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
        }
        finally
        {
            DisposeAll(bodies);
        }

        var order = await CreateOrderAsync(admin, Order(setup.CustomerId, Line(setup.CrownId, 1)) with { PatientReference = PatientMarker });
        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{order.GetProperty("id").GetGuid()}",
                   new { patientReference = PatientMarker + "-2", receivedDate = "2026-12-01", version = order.GetProperty("version").GetUInt32() + 1 }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
            Assert.DoesNotContain(PatientMarker, await stale.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.NotEmpty(Factory.Logs.Events);
        foreach (var logEvent in Factory.Logs.Events)
        {
            Assert.DoesNotContain(PatientMarker, logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.DoesNotContain(PatientMarker, string.Join(' ', logEvent.Properties.Values), StringComparison.Ordinal);
            Assert.DoesNotContain(PatientMarker, logEvent.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }
    }

    // ---- Helpers --------------------------------------------------------------------------------------------

    /// <summary>A customer (default ALL) and products: crown ALL 39517 / EUR 125.35, model ALL 4321, bridge (ALL only), unpriced.</summary>
    private static async Task<Setup> SetUpAsync(HttpClient admin)
    {
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var crown = await CreateProductAsync(admin, "KZ-01");
        var model = await CreateProductAsync(admin, "MD-01");
        var bridge = await CreateProductAsync(admin, "UR-01");
        var unpriced = await CreateProductAsync(admin, "PA-01");
        await SetStandardPricesAsync(admin, crown, all: 39517, eur: 125.35m);
        await SetStandardPricesAsync(admin, model, all: 4321, eur: null);
        return new Setup(customerId, "Klinika Alfa", crown, model, bridge, unpriced);
    }

    private sealed record Setup(Guid CustomerId, string CustomerName, Guid CrownId, Guid ModelId, Guid BridgeId, Guid UnpricedId);

    /// <summary>A creation body (camelCase JSON).</summary>
    private sealed record OrderBody(
        Guid CustomerId, Guid? DentistId, string Currency, string? PatientReference, string? ReceivedDate, string? DueDate, string? Notes, object[] Items, Guid[]? AssigneeIds);

    private static OrderBody Order(Guid customerId, params object[] items) => new(customerId, null, "ALL", null, null, null, null, items, null);

    private static object Line(Guid productId, int quantity, decimal? unitPrice = null) => new { productId, quantity, unitPrice };

    private static object LineWithId(Guid id, Guid productId, int quantity, decimal? unitPrice = null) => new { id, productId, quantity, unitPrice };

    private static void AssertPrices(JsonElement item, string standard, string suggested, string unit, string source, string line)
    {
        var prices = item.GetProperty("prices");
        Assert.Equal(standard, prices.GetProperty("standardPrice").GetRawText());
        Assert.Equal(suggested, prices.GetProperty("suggestedPrice").GetRawText());
        Assert.Equal(unit, prices.GetProperty("unitPrice").GetRawText());
        Assert.Equal(source, prices.GetProperty("priceSource").GetString());
        Assert.Equal(line, prices.GetProperty("lineTotal").GetRawText());
    }

    /// <summary>Whether the validation problem has an error for the field (keys compared ignoring case).</summary>
    private static bool HasError(JsonElement problem, string field) =>
        problem.GetProperty("errors").EnumerateObject().Any(error => string.Equals(error.Name, field, StringComparison.OrdinalIgnoreCase));

    private static void AssertContainsNone(string text, IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        }
    }

    private async Task<string> AllocateAsync(string documentType, bool commit)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DentalLabDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var number = await scope.ServiceProvider.GetRequiredService<DocumentNumberAllocator>().AllocateAsync(documentType, CancellationToken.None);
        if (commit)
        {
            await transaction.CommitAsync();
        }
        else
        {
            await transaction.RollbackAsync();
        }

        return number;
    }

    /// <summary>Waits until a session of this database waits for a row lock.</summary>
    private async Task WaitForLockWaitAsync()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (await Database.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") > 0)
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail("The order never waited for the row lock.");
    }

    private static async Task<JsonElement> CreateOrderAsync(HttpClient client, OrderBody body, Guid? key = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/orders", body, key ?? Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    /// <summary>A state-changing request with an antiforgery token and an Idempotency-Key.</summary>
    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, object body, Guid idempotencyKey) =>
        SendRawAsync(client, method, path, body, idempotencyKey.ToString());

    private static async Task<HttpResponseMessage> SendRawAsync(HttpClient client, HttpMethod method, string path, object body, string? idempotencyKey)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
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
}
