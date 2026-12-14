using System.Net;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The order-entry lookups added for the orders UI (T17) against real PostgreSQL: the read-only price
/// preview (same precedence as <c>PriceResolver</c>, permissions, nothing written) and the assignable
/// employee list (no <c>Users.Manage</c>, only id and name), plus assignees in the order list rows.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class OrderEntryLookupTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    [Fact]
    public async Task ThePreviewFollowsCustomerThenStandardThenMissingInTheRequestedCurrency()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customer = await CreateCustomerAsync(admin, "Klinika Gama");
        var crown = await CreateProductAsync(admin, "KZ-21");
        var model = await CreateProductAsync(admin, "MD-21");
        var free = await CreateProductAsync(admin, "FR-21");
        var unpriced = await CreateProductAsync(admin, "PA-21");
        await SetStandardPricesAsync(admin, crown, 39517m, 125.35m);
        await SetStandardPricesAsync(admin, model, 4321m, null);
        await SetStandardPricesAsync(admin, free, 0m, null);
        using (var price = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{customer}/prices", new { productId = crown, currency = "ALL", amount = 35000m }))
        {
            Assert.Equal(HttpStatusCode.Created, price.StatusCode);
        }

        var all = await PreviewAsync(admin, customer, "ALL", crown, model, free, unpriced, Guid.NewGuid());
        Assert.Equal(4, all.Count);
        AssertPreview(all[crown], "39517", "35000", "Customer");
        AssertPreview(all[model], "4321", "4321", "Standard");
        AssertPreview(all[free], "0", "0", "Standard");
        AssertPreview(all[unpriced], "null", "null", null);

        // EUR: only EUR prices, never converted; the ALL customer price doesn't apply.
        var eur = await PreviewAsync(admin, customer, "EUR", crown, model);
        AssertPreview(eur[crown], "125.35", "125.35", "Standard");
        AssertPreview(eur[model], "null", "null", null);

        // Read-only: nothing numbered, ordered or audited by previews.
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM documents.document_sequences"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'order'"));
    }

    [Fact]
    public async Task ThePreviewNeedsOrderEntryAndPricesViewAndValidatesItsQuery()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customer = await CreateCustomerAsync(admin, "Klinika Delta");
        var crown = await CreateProductAsync(admin, "KZ-31");
        await SetStandardPricesAsync(admin, crown, 39517m, null);

        await CreateUserAsync("creatorNoPrices", await CreateRoleAsync("Krijues pa çmime", Permissions.OrdersView, Permissions.OrdersCreate));
        await CreateUserAsync("priceAdmin", await CreateRoleAsync("Çmime", Permissions.CustomersView, Permissions.PricesView, Permissions.PricesManageCustomerPrices));
        await CreateUserAsync("creator", await CreateRoleAsync("Krijues", Permissions.OrdersCreate, Permissions.PricesView));
        await CreateUserAsync("editor", await CreateRoleAsync("Redaktues", Permissions.OrdersEdit, Permissions.PricesView));
        var path = $"/api/orders/price-preview?customerId={customer}&currency=ALL&productIds={crown}";

        foreach (var name in new[] { "creatorNoPrices", "priceAdmin" })
        {
            using var forbidden = await GetAsync(await SignInAsync(name), path);
            var text = await forbidden.Content.ReadAsStringAsync();
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
            Assert.DoesNotContain("39517", text, StringComparison.Ordinal);
        }

        using (var anonymous = await GetAsync(NewClient(), path))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        // Customers.View is not needed: the preview is part of order entry.
        foreach (var name in new[] { "creator", "editor" })
        {
            var preview = await GetJsonAsync(await SignInAsync(name), path);
            Assert.Equal("39517", preview[0].GetProperty("suggestedPrice").GetRawText());
        }

        var invalid = new (string Query, string Field)[]
        {
            ($"customerId={customer}&currency=ALL", "productIds"),
            ($"customerId={customer}&currency=USD&productIds={crown}", "currency"),
            ($"currency=ALL&productIds={crown}", "customerId"),
            ($"customerId={customer}&currency=ALL&" + string.Join('&', Enumerable.Range(0, 101).Select(_ => $"productIds={Guid.NewGuid()}")), "productIds"),
        };
        foreach (var (query, field) in invalid)
        {
            using var response = await GetAsync(admin, "/api/orders/price-preview?" + query);
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
            Assert.Contains(problem.GetProperty("errors").EnumerateObject(), error => string.Equals(error.Name, field, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task AssignableEmployeesAreActiveUsersByNameWithoutUsersManage()
    {
        await CreateAdministratorAsync("admin");
        var technicianRole = await CreateRoleAsync("Teknik", Permissions.OrdersView);
        var active = await CreateUserAsync("teknik.arben", technicianRole, user => user.FullName = "Arben Teknik");
        var noLogin = await CreateUserAsync("teknik.besa", technicianRole, user =>
        {
            user.FullName = "Besa Pa Hyrje";
            user.CanLogin = false;
        });
        await CreateUserAsync("teknik.joaktiv", technicianRole, user =>
        {
            user.FullName = "Cen Joaktiv";
            user.IsActive = false;
        });
        await CreateUserAsync("assigner", await CreateRoleAsync("Caktues", Permissions.OrdersAssign));
        await CreateUserAsync("none", await CreateRoleAsync("Asgjë", Permissions.CustomersView));

        var viewer = await SignInAsync("teknik.arben");
        using (var response = await GetAsync(viewer, "/api/orders/assignable-users?pageSize=100"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            var names = JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("fullName").GetString()).ToList();
            Assert.Contains("Arben Teknik", names);
            Assert.Contains("Besa Pa Hyrje", names);
            Assert.DoesNotContain("Cen Joaktiv", names);
            Assert.DoesNotContain("userName", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("teknik.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("role", text, StringComparison.OrdinalIgnoreCase);
        }

        var assigner = await SignInAsync("assigner");
        var found = await GetJsonAsync(assigner, "/api/orders/assignable-users?search=hyrje");
        Assert.Equal(noLogin, Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        // The search matches full names only, never user names.
        Assert.Equal(0, (await GetJsonAsync(assigner, "/api/orders/assignable-users?search=teknik.arben")).GetProperty("totalCount").GetInt32());
        Assert.Equal(active, (await GetJsonAsync(assigner, "/api/orders/assignable-users?search=Arben")).GetProperty("items")[0].GetProperty("id").GetGuid());

        using (var forbidden = await GetAsync(await SignInAsync("none"), "/api/orders/assignable-users"))
        {
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        using (var invalid = await GetAsync(assigner, "/api/orders/assignable-users?search=" + new string('x', 101)))
        {
            await ProblemDetailsAssert.IsProblemAsync(invalid, HttpStatusCode.BadRequest, "validation_failed");
        }
    }

    [Fact]
    public async Task OrderListRowsShowTheirAssignees()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView), user => user.FullName = "Dritan Teknik");
        var customer = await CreateCustomerAsync(admin, "Klinika Epsilon");
        var crown = await CreateProductAsync(admin, "KZ-41");
        await SetStandardPricesAsync(admin, crown, 1000m, null);

        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { customerId = customer, currency = "ALL", items = new[] { new { productId = crown, quantity = 1 } }, assigneeIds = new[] { technician } }),
        };
        request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using (var created = await admin.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var row = (await GetJsonAsync(admin, "/api/orders")).GetProperty("items")[0];
        var assignee = Assert.Single(row.GetProperty("assignees").EnumerateArray());
        Assert.Equal(technician, assignee.GetProperty("id").GetGuid());
        Assert.Equal("Dritan Teknik", assignee.GetProperty("name").GetString());
    }

    [Fact]
    public async Task TheListFiltersByAnInclusiveDueDateRangeBeforePaging()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customer = await CreateCustomerAsync(admin, "Klinika Zeta");
        var other = await CreateCustomerAsync(admin, "Klinika Eta");
        var crown = await CreateProductAsync(admin, "KZ-51");
        await SetStandardPricesAsync(admin, crown, 1000m, null);

        var first = await CreateOrderAsync(admin, customer, crown, "2026-02-01");
        var second = await CreateOrderAsync(admin, customer, crown, "2026-02-10");
        var third = await CreateOrderAsync(admin, customer, crown, "2026-02-20");
        await CreateOrderAsync(admin, customer, crown, null);
        var otherCustomers = await CreateOrderAsync(admin, other, crown, "2026-02-10");

        async Task<List<Guid>> Ids(string query) =>
            [.. (await GetJsonAsync(admin, "/api/orders?" + query)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

        // Both bounds are inclusive; orders without a due date are left out whenever a bound is given.
        Assert.Equal([otherCustomers, third, second], await Ids("dueDateFrom=2026-02-10&dueDateTo=2026-02-20"));
        Assert.Equal([otherCustomers, third, second], await Ids("dueDateFrom=2026-02-10"));
        Assert.Equal([otherCustomers, second, first], await Ids("dueDateTo=2026-02-10"));
        Assert.Equal([second], await Ids("dueDateFrom=2026-02-10&dueDateTo=2026-02-10&customerId=" + customer));
        Assert.Empty(await Ids("dueDateFrom=2026-03-01"));

        // Filtering happens before paging: the count and the pages cover the filtered orders only.
        var page = await GetJsonAsync(admin, "/api/orders?dueDateFrom=2026-02-01&pageSize=2&page=2");
        Assert.Equal(4, page.GetProperty("totalCount").GetInt32());
        Assert.Equal([second, first], page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList());
        Assert.Equal(5, (await GetJsonAsync(admin, "/api/orders")).GetProperty("totalCount").GetInt32());

        foreach (var query in new[] { "dueDateFrom=2026-02-20&dueDateTo=2026-02-10", "dueDateFrom=2026-13-01", "dueDateTo=bad" })
        {
            using var response = await GetAsync(admin, "/api/orders?" + query);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        }
    }

    // ---- Helpers -----------------------------------------------------------------------------------------

    private static async Task<Guid> CreateOrderAsync(HttpClient client, Guid customerId, Guid productId, string? dueDate)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { customerId, currency = "ALL", receivedDate = "2026-01-15", dueDate, items = new[] { new { productId, quantity = 1 } } }),
        };
        request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Dictionary<Guid, JsonElement>> PreviewAsync(HttpClient client, Guid customerId, string currency, params Guid[] productIds)
    {
        var query = string.Join('&', productIds.Select(id => $"productIds={id}"));
        var items = await GetJsonAsync(client, $"/api/orders/price-preview?customerId={customerId}&currency={currency}&{query}");
        return items.EnumerateArray().ToDictionary(item => item.GetProperty("productId").GetGuid());
    }

    private static void AssertPreview(JsonElement item, string standard, string suggested, string? source)
    {
        Assert.Equal(standard, item.GetProperty("standardPrice").GetRawText());
        Assert.Equal(suggested, item.GetProperty("suggestedPrice").GetRawText());
        Assert.Equal(source, item.GetProperty("source").GetString());
    }

    private static async Task<Guid> CreateCustomerAsync(HttpClient client, string name)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/customers", new { name, defaultCurrency = "ALL" });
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
}
