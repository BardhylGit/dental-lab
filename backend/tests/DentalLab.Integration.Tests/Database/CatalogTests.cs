using System.Net;
using System.Text.Json;
using DentalLab.Application.Catalog;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Integration.Tests.Api;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Product catalog and standard prices (T12, D007) against real PostgreSQL: separate Products and
/// Prices permissions, prices hidden without Prices.View, currency scale and non-negative constraints,
/// unique codes and price rows, missing prices never zero, lifecycle, concurrency and audit.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class CatalogTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    // ---- Permissions and price visibility ---------------------------------------------------------------

    [Fact]
    public async Task CatalogEndpointsRequireTheirPermissions()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var categoryId = await CreateCategoryAsync(admin, "Kurora");
        var productId = await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni", categoryId);
        await CreateUserAsync("none", await CreateRoleAsync("Pa katalog", [.. Permissions.All.Where(permission => !permission.StartsWith("Products.", StringComparison.Ordinal) && !permission.StartsWith("Prices.", StringComparison.Ordinal))]));
        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.ProductsView, Permissions.PricesView));
        await CreateUserAsync("catalog", await CreateRoleAsync("Katalog", Permissions.ProductsView, Permissions.ProductsManage));
        await CreateUserAsync("pricer", await CreateRoleAsync("Çmime", Permissions.ProductsView, Permissions.PricesView, Permissions.PricesManage));
        var none = await SignInAsync("none");
        var viewer = await SignInAsync("viewer");
        var catalogManager = await SignInAsync("catalog");
        var pricer = await SignInAsync("pricer");

        using (var anonymous = await GetAsync(NewClient(), "/api/products"))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        foreach (var path in new[] { "/api/products", $"/api/products/{productId}", "/api/product-categories" })
        {
            using var forbidden = await GetAsync(none, path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
            using var allowed = await GetAsync(viewer, path);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        var catalogWrites = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, "/api/products", new { code = "X", name = "X", unit = "copë" }),
            (HttpMethod.Put, $"/api/products/{productId}", new { code = "X", name = "X", unit = "copë", isActive = true, version = 0 }),
            (HttpMethod.Delete, $"/api/products/{productId}", null),
            (HttpMethod.Post, "/api/product-categories", new { name = "X" }),
            (HttpMethod.Put, $"/api/product-categories/{categoryId}", new { name = "X", version = 0 }),
            (HttpMethod.Delete, $"/api/product-categories/{categoryId}", null),
        };
        foreach (var client in new[] { none, viewer, pricer })
        {
            foreach (var (method, path, body) in catalogWrites)
            {
                using var response = await SendAsync(client, method, path, body);
                await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
            }
        }

        // Products.Manage alone doesn't set prices.
        foreach (var client in new[] { none, viewer, catalogManager })
        {
            using var prices = await SendAsync(client, HttpMethod.Put, $"/api/products/{productId}/prices", new { all = 1000, eur = (decimal?)null, version = 0 });
            await ProblemDetailsAssert.IsProblemAsync(prices, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.product_prices"));
        Assert.Equal("KZ-01", await Database.ScalarAsync<string>("SELECT \"Code\" FROM catalog.products"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" IN ('product', 'product_category')"));
    }

    [Fact]
    public async Task PricesAreNeverReturnedWithoutPricesView()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var productId = await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni");
        await SetPricesAsync(admin, productId, all: 12345, eur: 98.76m);
        await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.ProductsView, Permissions.ProductsManage));
        var tech = await SignInAsync("tech");

        foreach (var path in new[] { "/api/products", $"/api/products/{productId}" })
        {
            using var response = await GetAsync(tech, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("prices", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("12345", text, StringComparison.Ordinal);
            Assert.DoesNotContain("98.76", text, StringComparison.Ordinal);
        }

        // Also not echoed back after a catalog change by someone without Prices.View.
        var version = (await GetJsonAsync(tech, $"/api/products/{productId}")).GetProperty("version").GetUInt32();
        using var update = await SendAsync(tech, HttpMethod.Put, $"/api/products/{productId}", new { code = "KZ-01", name = "Kurorë zirkoni monolitike", unit = "copë", isActive = true, version });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.DoesNotContain("12345", await update.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var visible = await GetJsonAsync(admin, $"/api/products/{productId}");
        Assert.Equal(12345m, visible.GetProperty("prices").GetProperty("all").GetDecimal());
        Assert.Equal(98.76m, visible.GetProperty("prices").GetProperty("eur").GetDecimal());
        var listed = (await GetJsonAsync(admin, "/api/products")).GetProperty("items")[0];
        Assert.Equal(12345m, listed.GetProperty("prices").GetProperty("all").GetDecimal());
    }

    // ---- Products -----------------------------------------------------------------------------------------

    [Fact]
    public async Task AProductIsCreatedNormalizedActiveWithoutPricesAndAudited()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var categoryId = await CreateCategoryAsync(admin, "Kurora");

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/products", new { code = " kz-01 ", name = " Kurorë zirkoni ", unit = " copë ", categoryId });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await JsonAsync(response);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal($"/api/products/{id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal("KZ-01", created.GetProperty("code").GetString());
        Assert.Equal("Kurorë zirkoni", created.GetProperty("name").GetString());
        Assert.Equal("copë", created.GetProperty("unit").GetString());
        Assert.Equal("Kurora", created.GetProperty("category").GetProperty("name").GetString());
        Assert.True(created.GetProperty("isActive").GetBoolean());
        // No price yet: missing, not zero.
        Assert.Equal(JsonValueKind.Null, created.GetProperty("prices").GetProperty("all").ValueKind);
        Assert.Equal(JsonValueKind.Null, created.GetProperty("prices").GetProperty("eur").ValueKind);
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "ActorUserId" = '{adminId}' AND "EntityId" = '{id}' AND "CorrelationId" IS NOT NULL
               AND "Changes"->>'code' = 'KZ-01' AND "Changes"->>'category' = 'Kurora'
            FROM audit.entries WHERE "Action" = 'product.created'
            """));
    }

    [Fact]
    public async Task InvalidProductsAreRejectedByFieldAndLeaveNoTrace()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/products", new { code = "K Z/1", name = " ", unit = "" });
        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Superset(new HashSet<string> { "code", "name", "unit" }, problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToHashSet());

        using var unknownCategory = await SendAsync(admin, HttpMethod.Post, "/api/products", new { code = "KZ-01", name = "Kurorë", unit = "copë", categoryId = Guid.NewGuid() });
        var categoryProblem = await ProblemDetailsAssert.IsProblemAsync(unknownCategory, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(categoryProblem.GetProperty("errors").TryGetProperty("categoryId", out _));

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.products"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'product'"));
    }

    [Fact]
    public async Task ProductCodesAreUniqueIgnoringCase()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni");
        var otherId = await CreateProductAsync(admin, "PR-01", "Protezë");

        using var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/products", new { code = "kz-01", name = "Tjetër", unit = "copë" });
        await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "product_code_taken");

        var other = await GetJsonAsync(admin, $"/api/products/{otherId}");
        using var rename = await SendAsync(admin, HttpMethod.Put, $"/api/products/{otherId}", ProductBody("KZ-01", "Protezë", other.GetProperty("version").GetUInt32()));
        await ProblemDetailsAssert.IsProblemAsync(rename, HttpStatusCode.Conflict, "product_code_taken");

        var unique = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
            "INSERT INTO catalog.products (\"Id\", \"Code\", \"Name\", \"Unit\", \"IsActive\") VALUES (gen_random_uuid(), 'KZ-01', 'X', 'copë', true)"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, unique.SqlState);
        var lower = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
            "INSERT INTO catalog.products (\"Id\", \"Code\", \"Name\", \"Unit\", \"IsActive\") VALUES (gen_random_uuid(), 'kz-02', 'X', 'copë', true)"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, lower.SqlState);
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.products"));
    }

    [Fact]
    public async Task TheListIsSearchedFilteredAndPagedOnTheServer()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var crowns = await CreateCategoryAsync(admin, "Kurora");
        await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni", crowns);
        await CreateProductAsync(admin, "KM-01", "Kurorë metal-qeramikë", crowns);
        var denture = await CreateProductAsync(admin, "PR_01", "Protezë totale");
        await SetActiveAsync(admin, denture, false);

        var all = await GetJsonAsync(admin, "/api/products");
        Assert.Equal(["Kurorë metal-qeramikë", "Kurorë zirkoni", "Protezë totale"], Names(all));
        Assert.Equal(3, all.GetProperty("totalCount").GetInt32());

        var page = await GetJsonAsync(admin, "/api/products?page=2&pageSize=2");
        Assert.Equal(["Protezë totale"], Names(page));

        Assert.Equal(["Kurorë zirkoni"], Names(await GetJsonAsync(admin, "/api/products?search=kz-")));
        Assert.Equal(["Kurorë metal-qeramikë", "Kurorë zirkoni"], Names(await GetJsonAsync(admin, "/api/products?search=KURORË")));
        Assert.Equal(["Protezë totale"], Names(await GetJsonAsync(admin, "/api/products?search=_")));
        Assert.Equal(["Kurorë metal-qeramikë", "Kurorë zirkoni"], Names(await GetJsonAsync(admin, $"/api/products?categoryId={crowns}")));
        Assert.Equal(["Protezë totale"], Names(await GetJsonAsync(admin, "/api/products?isActive=false")));
        Assert.Equal(2, (await GetJsonAsync(admin, "/api/products?isActive=true")).GetProperty("totalCount").GetInt32());

        using var tooLarge = await GetAsync(admin, "/api/products?pageSize=101");
        await ProblemDetailsAssert.IsProblemAsync(tooLarge, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task UpdatesAreAuditedAndAStaleVersionChangesNothing()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var crowns = await CreateCategoryAsync(admin, "Kurora");
        var id = await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni");
        var version = (await GetJsonAsync(admin, $"/api/products/{id}")).GetProperty("version").GetUInt32();

        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/products/{id}", new { code = "kz-02", name = "Kurorë zirkoni", unit = "njësi", categoryId = crowns, isActive = false, version }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            var updated = await JsonAsync(update);
            Assert.Equal("KZ-02", updated.GetProperty("code").GetString());
            Assert.Equal("Kurora", updated.GetProperty("category").GetProperty("name").GetString());
            Assert.False(updated.GetProperty("isActive").GetBoolean());
        }

        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT "Changes"->'code'->>'from' = 'KZ-01' AND "Changes"->'code'->>'to' = 'KZ-02'
               AND "Changes"->'unit'->>'to' = 'njësi' AND "Changes"->'category'->>'to' = 'Kurora'
               AND "Changes"->'isActive'->>'to' = 'false' AND NOT ("Changes" ? 'name')
            FROM audit.entries WHERE "Action" = 'product.updated'
            """));

        using var stale = await SendAsync(admin, HttpMethod.Put, $"/api/products/{id}", ProductBody("KZ-03", "Tjetër", version));
        await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        Assert.Equal("KZ-02", (await GetJsonAsync(admin, $"/api/products/{id}")).GetProperty("code").GetString());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'product.updated'"));

        // Removing the category is a change too.
        var current = (await GetJsonAsync(admin, $"/api/products/{id}")).GetProperty("version").GetUInt32();
        using var uncategorized = await SendAsync(admin, HttpMethod.Put, $"/api/products/{id}", new { code = "KZ-02", name = "Kurorë zirkoni", unit = "njësi", categoryId = (Guid?)null, isActive = false, version = current });
        Assert.Equal(HttpStatusCode.OK, uncategorized.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(uncategorized)).GetProperty("category").ValueKind);
    }

    // ---- Standard prices ----------------------------------------------------------------------------------

    [Fact]
    public async Task StandardPricesAreIndependentPerCurrencyFollowTheScaleAndAreAudited()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni");

        var priced = await SetPricesAsync(admin, id, all: 15000, eur: 125.5m);
        Assert.Equal(15000m, priced.GetProperty("prices").GetProperty("all").GetDecimal());
        Assert.Equal("15000", priced.GetProperty("prices").GetProperty("all").GetRawText());
        Assert.Equal(125.50m, priced.GetProperty("prices").GetProperty("eur").GetDecimal());

        // Only EUR: ALL stays missing, never zero; an explicit zero is a real price.
        var onlyEur = await SetPricesAsync(admin, id, all: null, eur: 0m);
        Assert.Equal(JsonValueKind.Null, onlyEur.GetProperty("prices").GetProperty("all").ValueKind);
        Assert.Equal(0m, onlyEur.GetProperty("prices").GetProperty("eur").GetDecimal());
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM catalog.product_prices WHERE \"ProductId\" = '{id}'"));

        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT count(*) = 2
               AND bool_or("Changes"->'ALL'->>'from' IS NULL AND ("Changes"->'ALL'->>'to')::numeric = 15000 AND ("Changes"->'EUR'->>'to')::numeric = 125.5)
               AND bool_or(("Changes"->'ALL'->>'from')::numeric = 15000 AND "Changes"->'ALL'->>'to' IS NULL AND ("Changes"->'EUR'->>'to')::numeric = 0)
            FROM audit.entries WHERE "Action" = 'product.prices_updated'
            """));
    }

    [Theory]
    [InlineData("all", "1500.5")]
    [InlineData("all", "-1")]
    [InlineData("eur", "12.555")]
    [InlineData("eur", "-0.01")]
    [InlineData("eur", "10000000000000000")]
    public async Task PricesOutsideTheCurrencyScaleOrNegativeAreRejected(string currency, string amount)
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni");
        var version = (await GetJsonAsync(admin, $"/api/products/{id}")).GetProperty("version").GetUInt32();
        var value = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);

        using var response = await SendAsync(admin, HttpMethod.Put, $"/api/products/{id}/prices", new Dictionary<string, object?> { [currency] = value, ["version"] = version });

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty(currency, out _));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.product_prices"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'product.prices_updated'"));
    }

    [Fact]
    public async Task TheDatabaseEnforcesPriceConstraints()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni");
        await Database.ExecuteAsync($"INSERT INTO catalog.product_prices (\"ProductId\", \"Currency\", \"Amount\") VALUES ('{id}', 'EUR', 10.50)");

        foreach (var (values, state) in new[]
        {
            ($"'{id}', 'ALL', -1", PostgresErrorCodes.CheckViolation),
            ($"'{id}', 'ALL', 10.50", PostgresErrorCodes.CheckViolation),
            ($"'{id}', 'USD', 10", PostgresErrorCodes.CheckViolation),
            ($"'{id}', 'EUR', 11", PostgresErrorCodes.UniqueViolation),
            ($"gen_random_uuid(), 'EUR', 11", PostgresErrorCodes.ForeignKeyViolation),
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() =>
                Database.ExecuteAsync($"INSERT INTO catalog.product_prices (\"ProductId\", \"Currency\", \"Amount\") VALUES ({values})"));
            Assert.Equal(state, exception.SqlState);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.product_prices"));
    }

    [Fact]
    public async Task APriceChangeUsesTheProductVersionAndConcurrentChangesLetOneWin()
    {
        await CreateAdministratorAsync("admin");
        var first = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var id = await CreateProductAsync(first, "KZ-01", "Kurorë zirkoni");
        var version = (await GetJsonAsync(first, $"/api/products/{id}")).GetProperty("version").GetUInt32();

        var responses = await Task.WhenAll(
            SendAsync(first, HttpMethod.Put, $"/api/products/{id}/prices", new { all = 1000, eur = (decimal?)null, version }),
            SendAsync(second, HttpMethod.Put, $"/api/products/{id}/prices", new { all = 2000, eur = (decimal?)null, version }));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            await ProblemDetailsAssert.IsProblemAsync(Assert.Single(responses, response => response.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, "concurrency_conflict");
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.product_prices"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'product.prices_updated'"));

        // The price change advanced the product's version: an edit based on the old one is stale.
        using var staleEdit = await SendAsync(first, HttpMethod.Put, $"/api/products/{id}", ProductBody("KZ-01", "Kurorë", version));
        await ProblemDetailsAssert.IsProblemAsync(staleEdit, HttpStatusCode.Conflict, "concurrency_conflict");
    }

    // ---- Lifecycle and history ----------------------------------------------------------------------------

    [Fact]
    public async Task ProductsWithHistoryAreNeverDeletedAndCatalogChangesLeaveHistoryUntouched()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni");
        await SetPricesAsync(admin, id, all: 15000, eur: null);

        // Stands in for later document lines: a restricting reference plus their own snapshot.
        await Database.ExecuteAsync(
            $"""
            CREATE TABLE public.line_stand_in (
                "ProductId" uuid NOT NULL REFERENCES catalog.products ("Id") ON DELETE RESTRICT,
                "Code" text NOT NULL, "Name" text NOT NULL, "Currency" char(3) NOT NULL, "UnitPrice" numeric(18,2) NOT NULL);
            INSERT INTO public.line_stand_in VALUES ('{id}', 'KZ-01', 'Kurorë zirkoni', 'ALL', 15000);
            """);

        await SetPricesAsync(admin, id, all: 18000, eur: 150m);
        var version = (await GetJsonAsync(admin, $"/api/products/{id}")).GetProperty("version").GetUInt32();
        using (var rename = await SendAsync(admin, HttpMethod.Put, $"/api/products/{id}", new { code = "KZ-10", name = "Kurorë e re", unit = "copë", isActive = false, version }))
        {
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        }

        using (var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/products/{id}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(delete, HttpStatusCode.Conflict, "product_has_history");
        }

        Assert.True(await Database.ScalarAsync<bool>("SELECT \"Code\" = 'KZ-01' AND \"Name\" = 'Kurorë zirkoni' AND \"UnitPrice\" = 15000 FROM public.line_stand_in"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.products"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.product_prices"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'product.deleted'"));
    }

    [Fact]
    public async Task AProductWithoutHistoryIsDeletedWithItsPrices()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateProductAsync(admin, "KZ-01", "Gabim");
        await SetPricesAsync(admin, id, all: 100, eur: 1m);

        using var response = await SendAsync(admin, HttpMethod.Delete, $"/api/products/{id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.products"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.product_prices"));
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'product.deleted' AND \"EntityId\" = '{id}' AND \"Changes\"->>'code' = 'KZ-01'"));
        using var missing = await GetAsync(admin, $"/api/products/{id}");
        await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task InactiveProductsCantBeUsedOnNewDocuments()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni");

        Assert.True((await CheckAsync(id)).Succeeded);
        var unknown = await CheckAsync(Guid.NewGuid());
        Assert.Equal((AdministrationFailure.Invalid, "productId"), (unknown.Error!.Kind, unknown.Error.Field));

        await SetActiveAsync(admin, id, false);
        var inactive = await CheckAsync(id);
        Assert.Equal((AdministrationFailure.Conflict, CatalogErrorCodes.ProductInactive), (inactive.Error!.Kind, inactive.Error.Code));

        await SetActiveAsync(admin, id, true);
        Assert.True((await CheckAsync(id)).Succeeded);
    }

    // ---- Categories ---------------------------------------------------------------------------------------

    [Fact]
    public async Task CategoriesHaveUniqueNamesAndCantBeDeletedWhileInUse()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var crowns = await CreateCategoryAsync(admin, " Kurora ");
        var empty = await CreateCategoryAsync(admin, "Të tjera");
        await CreateProductAsync(admin, "KZ-01", "Kurorë zirkoni", crowns);

        using (var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/product-categories", new { name = "KURORA" }))
        {
            await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "category_name_taken");
        }

        var categories = await GetJsonAsync(admin, "/api/product-categories");
        Assert.Equal(["Kurora", "Të tjera"], categories.EnumerateArray().Select(category => category.GetProperty("name").GetString()!).ToArray());
        Assert.Equal(1, categories[0].GetProperty("productCount").GetInt32());

        using (var rename = await SendAsync(admin, HttpMethod.Put, $"/api/product-categories/{empty}", new { name = "Kurora", version = categories[1].GetProperty("version").GetUInt32() }))
        {
            await ProblemDetailsAssert.IsProblemAsync(rename, HttpStatusCode.Conflict, "category_name_taken");
        }

        using (var rename = await SendAsync(admin, HttpMethod.Put, $"/api/product-categories/{empty}", new { name = "Protezat", version = categories[1].GetProperty("version").GetUInt32() }))
        {
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        }

        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/product-categories/{empty}", new { name = "Protezat 2", version = categories[1].GetProperty("version").GetUInt32() }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        using (var inUse = await SendAsync(admin, HttpMethod.Delete, $"/api/product-categories/{crowns}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(inUse, HttpStatusCode.Conflict, "category_in_use");
        }

        using (var deleted = await SendAsync(admin, HttpMethod.Delete, $"/api/product-categories/{empty}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM catalog.product_categories"));
        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT count(*) FILTER (WHERE "Action" = 'product_category.created') = 2
               AND count(*) FILTER (WHERE "Action" = 'product_category.updated' AND "Changes"->'name'->>'to' = 'Protezat') = 1
               AND count(*) FILTER (WHERE "Action" = 'product_category.deleted' AND "Changes"->>'name' = 'Protezat') = 1
            FROM audit.entries WHERE "EntityType" = 'product_category'
            """));
    }

    // ---- Helpers ------------------------------------------------------------------------------------------

    private async Task<AdministrationResult<Done>> CheckAsync(Guid productId)
    {
        using var scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CatalogService>().CheckUsableForNewDocumentAsync(productId, CancellationToken.None);
    }

    private static object ProductBody(string code, string name, uint version, bool isActive = true) =>
        new { code, name, unit = "copë", categoryId = (Guid?)null, isActive, version };

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string name)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/product-categories", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateProductAsync(HttpClient client, string code, string name, Guid? categoryId = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/products", new { code, name, unit = "copë", categoryId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> SetPricesAsync(HttpClient client, Guid id, decimal? all, decimal? eur)
    {
        var version = (await GetJsonAsync(client, $"/api/products/{id}")).GetProperty("version").GetUInt32();
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/products/{id}/prices", new { all, eur, version });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task SetActiveAsync(HttpClient client, Guid id, bool isActive)
    {
        var current = await GetJsonAsync(client, $"/api/products/{id}");
        var category = current.GetProperty("category");
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/products/{id}", new
        {
            code = current.GetProperty("code").GetString(),
            name = current.GetProperty("name").GetString(),
            unit = current.GetProperty("unit").GetString(),
            categoryId = category.ValueKind == JsonValueKind.Null ? (Guid?)null : category.GetProperty("id").GetGuid(),
            isActive,
            version = current.GetProperty("version").GetUInt32(),
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string[] Names(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];
}
