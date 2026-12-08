using System.Net;
using System.Text.Json;
using DentalLab.Application.Catalog;
using DentalLab.Application.Identity;
using DentalLab.Domain.Catalog;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Customer-specific prices and price resolution (T13, D007, D009, D010) against real PostgreSQL:
/// permissions and price hiding, currency scale, uniqueness and non-negative constraints, customer
/// price before standard price, no zero and no cross-currency fallback, authorized manual prices,
/// snapshots unaffected by later changes, concurrency and transactional audit.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class CustomerPricingTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    // ---- Permissions and price visibility -----------------------------------------------------------------

    [Fact]
    public async Task CustomerPriceEndpointsRequireTheirPermissions()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var productId = await CreateProductAsync(admin, "KZ-01");
        var priceId = await CreateCustomerPriceAsync(admin, customerId, productId, "ALL", 48213);
        await CreateUserAsync("customers", await CreateRoleAsync("Klientë", Permissions.CustomersView, Permissions.CustomersManage, Permissions.ProductsView));
        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.CustomersView, Permissions.PricesView));
        await CreateUserAsync("noCustomers", await CreateRoleAsync("Pa klientë", Permissions.PricesView, Permissions.PricesManageCustomerPrices, Permissions.PricesManage));
        await CreateUserAsync("standard", await CreateRoleAsync("Standard", Permissions.CustomersView, Permissions.PricesView, Permissions.PricesManage));
        var customers = await SignInAsync("customers");
        var viewer = await SignInAsync("viewer");
        var noCustomers = await SignInAsync("noCustomers");
        var standard = await SignInAsync("standard");
        var list = $"/api/customers/{customerId}/prices";
        var item = $"{list}/{priceId}";

        using (var anonymous = await GetAsync(NewClient(), list))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        foreach (var path in new[] { list, item })
        {
            foreach (var client in new[] { customers, noCustomers })
            {
                using var forbidden = await GetAsync(client, path);
                await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
            }

            using var allowed = await GetAsync(viewer, path);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        // Prices.ManageCustomerPrices is required; Prices.Manage (standard prices) and Prices.View don't suffice.
        var writes = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, list, new { productId, currency = "EUR", amount = 10 }),
            (HttpMethod.Put, item, new { amount = 1, version = 0 }),
            (HttpMethod.Delete, item, null),
        };
        foreach (var client in new[] { customers, viewer, noCustomers, standard })
        {
            foreach (var (method, path, body) in writes)
            {
                using var response = await SendAsync(client, method, path, body);
                await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
            }
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.customer_prices"));
        Assert.Equal(48213m, await Database.ScalarAsync<decimal>("SELECT \"Amount\" FROM catalog.customer_prices"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'customer_price'"));
    }

    [Fact]
    public async Task ManagersWithoutPricesViewChangePricesWithoutSeeingThem()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var productId = await CreateProductAsync(admin, "KZ-01");
        await SetStandardPricesAsync(admin, productId, all: 39517, eur: null);
        await CreateUserAsync("clerk", await CreateRoleAsync("Çmime klientësh", Permissions.CustomersView, Permissions.PricesManageCustomerPrices));
        var clerk = await SignInAsync("clerk");

        using var created = await SendAsync(clerk, HttpMethod.Post, $"/api/customers/{customerId}/prices", new { productId, currency = "ALL", amount = 48213 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdText = await created.Content.ReadAsStringAsync();
        Assert.DoesNotContain("prices", createdText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("48213", createdText, StringComparison.Ordinal);
        Assert.DoesNotContain("39517", createdText, StringComparison.Ordinal);
        var body = JsonDocument.Parse(createdText).RootElement;

        using var updated = await SendAsync(clerk, HttpMethod.Put, $"/api/customers/{customerId}/prices/{body.GetProperty("id").GetGuid()}", new { amount = 50001, version = body.GetProperty("version").GetUInt32() });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedText = await updated.Content.ReadAsStringAsync();
        Assert.DoesNotContain("50001", updatedText, StringComparison.Ordinal);
        Assert.DoesNotContain("39517", updatedText, StringComparison.Ordinal);
        Assert.Equal(50001m, await Database.ScalarAsync<decimal>("SELECT \"Amount\" FROM catalog.customer_prices"));
    }

    // ---- Lifecycle, validation and audit ------------------------------------------------------------------

    [Fact]
    public async Task CustomerPricesAreCreatedChangedRemovedAndAudited()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var productId = await CreateProductAsync(admin, "KZ-01");
        await SetStandardPricesAsync(admin, productId, all: 15000, eur: 125m);

        using var created = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{customerId}/prices", new { productId, currency = "ALL", amount = 12000 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var price = await JsonAsync(created);
        var id = price.GetProperty("id").GetGuid();
        Assert.Equal($"/api/customers/{customerId}/prices/{id}", created.Headers.Location?.AbsolutePath);
        Assert.Equal("KZ-01", price.GetProperty("productCode").GetString());
        Assert.Equal("ALL", price.GetProperty("currency").GetString());
        Assert.Equal("12000", price.GetProperty("prices").GetProperty("amount").GetRawText());
        Assert.Equal("15000", price.GetProperty("prices").GetProperty("standardAmount").GetRawText());

        // An explicit zero is a real price; ALL and EUR are independent.
        using (var zero = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{customerId}/prices", new { productId, currency = "EUR", amount = 0 }))
        {
            Assert.Equal(HttpStatusCode.Created, zero.StatusCode);
            Assert.Equal(0m, (await JsonAsync(zero)).GetProperty("prices").GetProperty("amount").GetDecimal());
        }

        using (var duplicate = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{customerId}/prices", new { productId, currency = "ALL", amount = 1 }))
        {
            await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "customer_price_exists");
        }

        var version = price.GetProperty("version").GetUInt32();
        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{customerId}/prices/{id}", new { amount = 11000, version }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            Assert.Equal(11000m, (await JsonAsync(update)).GetProperty("prices").GetProperty("amount").GetDecimal());
        }

        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{customerId}/prices/{id}", new { amount = 1, version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        var listed = await GetJsonAsync(admin, $"/api/customers/{customerId}/prices?currency=ALL");
        Assert.Equal(1, listed.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, (await GetJsonAsync(admin, $"/api/customers/{customerId}/prices?search=kz-")).GetProperty("totalCount").GetInt32());

        using (var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{customerId}/prices/{id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.customer_prices"));
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT count(*) FILTER (WHERE "Action" = 'customer_price.created') = 2
               AND count(*) FILTER (WHERE "Action" = 'customer_price.updated') = 1
               AND count(*) FILTER (WHERE "Action" = 'customer_price.deleted') = 1
               AND bool_and("ActorUserId" = '{adminId}' AND "Changes"->>'customerId' = '{customerId}' AND "Changes"->>'productCode' = 'KZ-01')
               AND bool_or("Action" = 'customer_price.updated' AND "EntityId" = '{id}'
                   AND ("Changes"->'amount'->>'from')::numeric = 12000 AND ("Changes"->'amount'->>'to')::numeric = 11000)
               AND bool_or("Action" = 'customer_price.deleted' AND ("Changes"->>'amount')::numeric = 11000)
            FROM audit.entries WHERE "EntityType" = 'customer_price'
            """));
    }

    [Theory]
    [InlineData("ALL", "1500.5", "amount")]
    [InlineData("ALL", "-1", "amount")]
    [InlineData("EUR", "12.555", "amount")]
    [InlineData("EUR", "-0.01", "amount")]
    [InlineData("USD", "10", "currency")]
    [InlineData("eur", "10", "currency")]
    public async Task InvalidCustomerPricesAreRejected(string currency, string amount, string field)
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var productId = await CreateProductAsync(admin, "KZ-01");

        using var response = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{customerId}/prices",
            new { productId, currency, amount = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture) });

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.customer_prices"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'customer_price'"));
    }

    [Fact]
    public async Task ChangesFollowThePricesOwnCurrencyAndCustomer()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var alfa = await CreateCustomerAsync(admin, "Klinika Alfa");
        var beta = await CreateCustomerAsync(admin, "Klinika Beta");
        var productId = await CreateProductAsync(admin, "KZ-01");
        var priceId = await CreateCustomerPriceAsync(admin, alfa, productId, "ALL", 12000);
        var version = (await GetJsonAsync(admin, $"/api/customers/{alfa}/prices/{priceId}")).GetProperty("version").GetUInt32();

        using (var fraction = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{alfa}/prices/{priceId}", new { amount = 10.5m, version }))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(fraction, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("amount", out _));
        }

        foreach (var path in new[] { $"/api/customers/{beta}/prices/{priceId}", $"/api/customers/{Guid.NewGuid()}/prices" })
        {
            using var missing = await GetAsync(admin, path);
            await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.NotFound, "not_found");
        }

        using (var otherCustomer = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{beta}/prices/{priceId}", new { amount = 1, version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(otherCustomer, HttpStatusCode.NotFound, "not_found");
        }

        using (var unknownCustomer = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{Guid.NewGuid()}/prices", new { productId, currency = "ALL", amount = 1 }))
        {
            await ProblemDetailsAssert.IsProblemAsync(unknownCustomer, HttpStatusCode.NotFound, "not_found");
        }

        using (var unknownProduct = await SendAsync(admin, HttpMethod.Post, $"/api/customers/{alfa}/prices", new { productId = Guid.NewGuid(), currency = "ALL", amount = 1 }))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(unknownProduct, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("productId", out _));
        }

        Assert.Equal(12000m, await Database.ScalarAsync<decimal>("SELECT \"Amount\" FROM catalog.customer_prices"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'customer_price'"));
    }

    [Fact]
    public async Task TheDatabaseEnforcesCustomerPriceConstraints()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var productId = await CreateProductAsync(admin, "KZ-01");
        await Database.ExecuteAsync($"INSERT INTO catalog.customer_prices (\"Id\", \"CustomerId\", \"ProductId\", \"Currency\", \"Amount\") VALUES (gen_random_uuid(), '{customerId}', '{productId}', 'EUR', 10.50)");

        foreach (var (values, state) in new[]
        {
            ($"'{customerId}', '{productId}', 'ALL', -1", PostgresErrorCodes.CheckViolation),
            ($"'{customerId}', '{productId}', 'ALL', 10.50", PostgresErrorCodes.CheckViolation),
            ($"'{customerId}', '{productId}', 'USD', 10", PostgresErrorCodes.CheckViolation),
            ($"'{customerId}', '{productId}', 'EUR', 11", PostgresErrorCodes.UniqueViolation),
            ($"'{customerId}', gen_random_uuid(), 'EUR', 11", PostgresErrorCodes.ForeignKeyViolation),
            ($"gen_random_uuid(), '{productId}', 'EUR', 11", PostgresErrorCodes.ForeignKeyViolation),
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
                $"INSERT INTO catalog.customer_prices (\"Id\", \"CustomerId\", \"ProductId\", \"Currency\", \"Amount\") VALUES (gen_random_uuid(), {values})"));
            Assert.Equal(state, exception.SqlState);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.customer_prices"));
    }

    [Fact]
    public async Task PricingConfigurationGoesWithACustomerDeletedWithoutHistory()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Gabim");
        var productId = await CreateProductAsync(admin, "KZ-01");
        await CreateCustomerPriceAsync(admin, customerId, productId, "ALL", 100);

        using var response = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{customerId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.customer_prices"));
    }

    // ---- Concurrency --------------------------------------------------------------------------------------

    [Fact]
    public async Task ConcurrentCreationsAndChangesLetExactlyOneWin()
    {
        await CreateAdministratorAsync("admin");
        var first = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(first, "Klinika Alfa");
        var productId = await CreateProductAsync(first, "KZ-01");
        var path = $"/api/customers/{customerId}/prices";

        var creations = await Task.WhenAll(
            SendAsync(first, HttpMethod.Post, path, new { productId, currency = "ALL", amount = 1000 }),
            SendAsync(second, HttpMethod.Post, path, new { productId, currency = "ALL", amount = 2000 }));
        Guid id;
        try
        {
            id = (await JsonAsync(Assert.Single(creations, response => response.StatusCode == HttpStatusCode.Created))).GetProperty("id").GetGuid();
            await ProblemDetailsAssert.IsProblemAsync(Assert.Single(creations, response => response.StatusCode != HttpStatusCode.Created), HttpStatusCode.Conflict, "customer_price_exists");
        }
        finally
        {
            DisposeAll(creations);
        }

        var version = (await GetJsonAsync(first, $"{path}/{id}")).GetProperty("version").GetUInt32();
        var updates = await Task.WhenAll(
            SendAsync(first, HttpMethod.Put, $"{path}/{id}", new { amount = 3000, version }),
            SendAsync(second, HttpMethod.Put, $"{path}/{id}", new { amount = 4000, version }));
        try
        {
            Assert.Single(updates, response => response.StatusCode == HttpStatusCode.OK);
            await ProblemDetailsAssert.IsProblemAsync(Assert.Single(updates, response => response.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, "concurrency_conflict");
        }
        finally
        {
            DisposeAll(updates);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.customer_prices"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'customer_price.created'"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'customer_price.updated'"));
    }

    // ---- Price resolution ---------------------------------------------------------------------------------

    [Fact]
    public async Task TheCustomerPriceWinsThenTheStandardPriceInTheSameCurrencyOnly()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var alfa = await CreateCustomerAsync(admin, "Klinika Alfa", defaultCurrency: "EUR");
        var beta = await CreateCustomerAsync(admin, "Klinika Beta");
        var crown = await CreateProductAsync(admin, "KZ-01");
        var bridge = await CreateProductAsync(admin, "UR-01");
        var model = await CreateProductAsync(admin, "MD-01");
        await SetStandardPricesAsync(admin, crown, all: 15000, eur: 125m);
        await SetStandardPricesAsync(admin, bridge, all: 20000, eur: null);
        await SetStandardPricesAsync(admin, model, all: null, eur: 0m);
        var alfaCrown = await CreateCustomerPriceAsync(admin, alfa, crown, "ALL", 12000);
        await CreateCustomerPriceAsync(admin, alfa, bridge, "ALL", 0);

        var all = await ResolveAsync(alfa, "ALL", crown, bridge, model, Guid.NewGuid());
        Assert.Equal(3, all.Count);
        Assert.Equal((12000m, PriceSources.Customer), (all[crown].SuggestedPrice, all[crown].Source));
        Assert.Equal(15000m, all[crown].StandardPrice);
        Assert.Equal((0m, PriceSources.Customer), (all[bridge].SuggestedPrice, all[bridge].Source));
        Assert.True(all[model].IsMissing);
        Assert.Null(all[model].Source);

        // The requested document currency decides, not the customer's default currency (EUR) and never a conversion.
        var eur = await ResolveAsync(alfa, "EUR", crown, bridge, model);
        Assert.Equal((125m, PriceSources.Standard), (eur[crown].SuggestedPrice, eur[crown].Source));
        Assert.True(eur[bridge].IsMissing);
        Assert.Equal((0m, PriceSources.Standard), (eur[model].SuggestedPrice, eur[model].Source));

        // Customers are independent.
        var other = await ResolveAsync(beta, "ALL", crown, bridge);
        Assert.Equal((15000m, PriceSources.Standard), (other[crown].SuggestedPrice, other[crown].Source));
        Assert.Equal((20000m, PriceSources.Standard), (other[bridge].SuggestedPrice, other[bridge].Source));

        // Removing the customer price restores the standard price.
        using (var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{alfa}/prices/{alfaCrown}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        var restored = await ResolveAsync(alfa, "ALL", crown);
        Assert.Equal((15000m, PriceSources.Standard), (restored[crown].SuggestedPrice, restored[crown].Source));
    }

    [Fact]
    public async Task ALineGetsTheResolvedPriceOrAnAuthorizedManualPriceAndNeverZeroForAMissingOne()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var priced = await CreateProductAsync(admin, "KZ-01");
        var unpriced = await CreateProductAsync(admin, "MD-01");
        await SetStandardPricesAsync(admin, priced, all: null, eur: 125m);
        var prices = await ResolveAsync(customerId, "EUR", priced, unpriced);

        var standard = PriceResolver.Finalize(prices[priced], manualPrice: null, canOverride: false);
        Assert.Equal(new PriceSnapshot("EUR", 125m, 125m, 125m, PriceSources.Standard), standard.Value);

        var manual = PriceResolver.Finalize(prices[priced], manualPrice: 99.90m, canOverride: true);
        Assert.Equal(new PriceSnapshot("EUR", 125m, 125m, 99.90m, PriceSources.Manual), manual.Value);

        var unauthorized = PriceResolver.Finalize(prices[priced], manualPrice: 99.90m, canOverride: false);
        Assert.Equal((AdministrationFailure.Forbidden, PricingErrorCodes.PriceOverrideForbidden), (unauthorized.Error!.Kind, unauthorized.Error.Code));

        var offScale = PriceResolver.Finalize(prices[priced], manualPrice: 99.999m, canOverride: true);
        Assert.Equal((AdministrationFailure.Invalid, "unitPrice"), (offScale.Error!.Kind, offScale.Error.Field));

        var missing = PriceResolver.Finalize(prices[unpriced], manualPrice: null, canOverride: true);
        Assert.Equal((AdministrationFailure.Conflict, PricingErrorCodes.PriceMissing), (missing.Error!.Kind, missing.Error.Code));

        var manualForMissing = PriceResolver.Finalize(prices[unpriced], manualPrice: 50m, canOverride: true);
        Assert.Equal(new PriceSnapshot("EUR", null, null, 50m, PriceSources.Manual), manualForMissing.Value);
    }

    [Fact]
    public async Task PriceChangesNeverTouchExistingSnapshots()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var productId = await CreateProductAsync(admin, "KZ-01");
        await SetStandardPricesAsync(admin, productId, all: 15000, eur: null);
        var priceId = await CreateCustomerPriceAsync(admin, customerId, productId, "ALL", 12000);
        var snapshot = PriceResolver.Finalize((await ResolveAsync(customerId, "ALL", productId))[productId], null, false).Value!;

        // Stands in for a later document line: it stores its own snapshot and references the product.
        await Database.ExecuteAsync(string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"""
            CREATE TABLE public.priced_line_stand_in (
                "ProductId" uuid NOT NULL REFERENCES catalog.products ("Id") ON DELETE RESTRICT,
                "Currency" char(3) NOT NULL, "StandardPrice" numeric(18,2), "SuggestedPrice" numeric(18,2),
                "FinalPrice" numeric(18,2) NOT NULL, "Source" text NOT NULL);
            INSERT INTO public.priced_line_stand_in VALUES ('{productId}', '{snapshot.Currency}', {snapshot.StandardPrice}, {snapshot.SuggestedPrice}, {snapshot.FinalPrice}, '{snapshot.Source}');
            """));

        var version = (await GetJsonAsync(admin, $"/api/customers/{customerId}/prices/{priceId}")).GetProperty("version").GetUInt32();
        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{customerId}/prices/{priceId}", new { amount = 9000, version }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        await SetStandardPricesAsync(admin, productId, all: 18000, eur: null);
        using (var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{customerId}/prices/{priceId}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        Assert.True(await Database.ScalarAsync<bool>(
            "SELECT \"StandardPrice\" = 15000 AND \"SuggestedPrice\" = 12000 AND \"FinalPrice\" = 12000 AND \"Source\" = 'Customer' FROM public.priced_line_stand_in"));
        Assert.Equal(18000m, (await ResolveAsync(customerId, "ALL", productId))[productId].SuggestedPrice);
    }

    // ---- Audit price visibility (T12 correction) ----------------------------------------------------------

    [Fact]
    public async Task AuditViewAloneNeverRevealsStandardOrCustomerPrices()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var customerId = await CreateCustomerAsync(admin, "Klinika Alfa");
        var productId = await CreateProductAsync(admin, "KZ-01");
        await SetStandardPricesAsync(admin, productId, all: 39517, eur: 71.23m);
        var priceId = await CreateCustomerPriceAsync(admin, customerId, productId, "ALL", 48213);
        var version = (await GetJsonAsync(admin, $"/api/customers/{customerId}/prices/{priceId}")).GetProperty("version").GetUInt32();
        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/customers/{customerId}/prices/{priceId}", new { amount = 46871, version }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/customers/{customerId}/prices/{priceId}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        await CreateUserAsync("auditor", await CreateRoleAsync("Auditues", Permissions.AuditView));
        await CreateUserAsync("pricer", await CreateRoleAsync("Çmime", Permissions.PricesView, Permissions.ProductsView, Permissions.CustomersView));
        var auditor = await SignInAsync("auditor");
        var pricer = await SignInAsync("pricer");
        string[] amounts = ["39517", "71.23", "48213", "46871"];

        // Audit.View alone: every price event is listed, without any amount anywhere in the response.
        foreach (var query in new[] { "/api/audit?pageSize=100", "/api/audit?entityType=customer_price", "/api/audit?action=product.prices_updated", $"/api/audit?entityId={priceId}" })
        {
            using var response = await GetAsync(auditor, query);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            foreach (var amount in amounts)
            {
                Assert.DoesNotContain(amount, text, StringComparison.Ordinal);
            }
        }

        var hidden = Entries(await GetJsonAsync(auditor, "/api/audit?pageSize=100"));
        Assert.Equal(4, hidden.Count(entry => entry.Action is "product.prices_updated" or "customer_price.created" or "customer_price.updated" or "customer_price.deleted"));
        var standardChange = Changes(hidden.Single(entry => entry.Action == "product.prices_updated"));
        Assert.True(standardChange.GetProperty("ALLChanged").GetBoolean());
        Assert.True(standardChange.GetProperty("EURChanged").GetBoolean());
        var customerChange = Changes(hidden.Single(entry => entry.Action == "customer_price.updated"));
        Assert.Equal(customerId.ToString(), customerChange.GetProperty("customerId").GetString());
        Assert.Equal("KZ-01", customerChange.GetProperty("productCode").GetString());
        Assert.Equal("ALL", customerChange.GetProperty("currency").GetString());
        Assert.True(customerChange.GetProperty("amountChanged").GetBoolean());
        Assert.False(customerChange.TryGetProperty("amount", out _));
        // Other entries are unaffected.
        Assert.Equal("KZ-01", Changes(hidden.Single(entry => entry.Action == "product.created")).GetProperty("code").GetString());

        // Audit.View and Prices.View: the full values (the stored entries are unchanged).
        var full = Entries(await GetJsonAsync(admin, "/api/audit?pageSize=100"));
        var fullCustomerChange = Changes(full.Single(entry => entry.Action == "customer_price.updated"));
        Assert.Equal(48213m, fullCustomerChange.GetProperty("amount").GetProperty("from").GetDecimal());
        Assert.Equal(46871m, fullCustomerChange.GetProperty("amount").GetProperty("to").GetDecimal());
        Assert.Equal(39517m, Changes(full.Single(entry => entry.Action == "product.prices_updated")).GetProperty("ALL").GetProperty("to").GetDecimal());
        Assert.Equal(4L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Changes\" ? 'amount' OR \"Changes\" ? 'ALL'"));

        // Prices.View without Audit.View grants no audit access.
        using var noAudit = await GetAsync(pricer, "/api/audit");
        await ProblemDetailsAssert.IsProblemAsync(noAudit, HttpStatusCode.Forbidden, "forbidden");
    }

    // ---- Helpers ------------------------------------------------------------------------------------------

    private async Task<IReadOnlyDictionary<Guid, ResolvedPrice>> ResolveAsync(Guid customerId, string currency, params Guid[] productIds)
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PriceResolver>().ResolveAsync(customerId, currency, productIds, CancellationToken.None);
    }

    private static List<(string Action, string? Changes)> Entries(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => (item.GetProperty("action").GetString()!, item.GetProperty("changes").GetString()))];

    private static JsonElement Changes((string Action, string? Changes) entry) => JsonDocument.Parse(entry.Changes!).RootElement;

    private static void DisposeAll(IEnumerable<HttpResponseMessage> responses)
    {
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    private static async Task<Guid> CreateCustomerAsync(HttpClient client, string name, string defaultCurrency = "ALL")
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/customers", new { name, defaultCurrency });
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

    private static async Task<Guid> CreateCustomerPriceAsync(HttpClient client, Guid customerId, Guid productId, string currency, decimal amount)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/customers/{customerId}/prices", new { productId, currency, amount });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }
}
