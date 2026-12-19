using System.Net;
using System.Text.Json;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// Materials, material categories, suppliers, optional costs and batches (T28, D006, D017) against real
/// PostgreSQL: Materials.View/Manage, cost hidden without Materials.ViewCost (responses and audit), the
/// unit's quantity decimals, lot and expiry storage, deactivation instead of deletion with history,
/// concurrency and audit. No stock column or BOM (the T29 ledger is in <see cref="InventoryMovementTests"/>).
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class MaterialTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    // ---- Permissions and cost visibility --------------------------------------------------------------

    [Fact]
    public async Task MaterialEndpointsRequireTheirPermissions()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var categoryId = await CreateCategoryAsync(admin, "Zirkon");
        var supplierId = await CreateSupplierAsync(admin, "Dental Depo");
        var materialId = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni", tracksBatches: true);
        var batchId = await CreateBatchAsync(admin, materialId, "LOT-1", new DateOnly(2027, 5, 31));
        await CreateUserAsync("none", await CreateRoleAsync("Pa materiale", [.. Permissions.All.Where(permission => !permission.StartsWith("Materials.", StringComparison.Ordinal))]));
        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.MaterialsView, Permissions.MaterialsViewCost));
        await CreateUserAsync("manager", await CreateRoleAsync("Magazinier", Permissions.MaterialsView, Permissions.MaterialsManage));
        await CreateUserAsync("costs", await CreateRoleAsync("Kosto", Permissions.MaterialsView, Permissions.MaterialsManage, Permissions.MaterialsViewCost));
        var none = await SignInAsync("none");
        var viewer = await SignInAsync("viewer");
        var manager = await SignInAsync("manager");
        var costs = await SignInAsync("costs");

        using (var anonymous = await GetAsync(NewClient(), "/api/materials"))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        foreach (var path in new[]
        {
            "/api/materials", $"/api/materials/{materialId}", "/api/material-categories", "/api/suppliers", $"/api/suppliers/{supplierId}",
            $"/api/materials/{materialId}/batches", $"/api/materials/{materialId}/batches/{batchId}",
        })
        {
            using var forbidden = await GetAsync(none, path);
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
            using var allowed = await GetAsync(viewer, path);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        var writes = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Post, "/api/materials", MaterialBody("X", "X")),
            (HttpMethod.Put, $"/api/materials/{materialId}", new { code = "X", name = "X", unit = "g", quantityDecimals = 3, tracksBatches = true, isActive = true, version = 0 }),
            (HttpMethod.Delete, $"/api/materials/{materialId}", null),
            (HttpMethod.Post, "/api/material-categories", new { name = "X" }),
            (HttpMethod.Put, $"/api/material-categories/{categoryId}", new { name = "X", version = 0 }),
            (HttpMethod.Delete, $"/api/material-categories/{categoryId}", null),
            (HttpMethod.Post, "/api/suppliers", new { name = "X" }),
            (HttpMethod.Put, $"/api/suppliers/{supplierId}", new { name = "X", isActive = true, version = 0 }),
            (HttpMethod.Delete, $"/api/suppliers/{supplierId}", null),
            (HttpMethod.Post, $"/api/materials/{materialId}/batches", new { lotNumber = "X" }),
            (HttpMethod.Put, $"/api/materials/{materialId}/batches/{batchId}", new { lotNumber = "X", isActive = true, version = 0 }),
            (HttpMethod.Delete, $"/api/materials/{materialId}/batches/{batchId}", null),
        };
        foreach (var client in new[] { none, viewer })
        {
            foreach (var (method, path, body) in writes)
            {
                using var response = await SendAsync(client, method, path, body);
                await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
            }
        }

        // The cost needs both Materials.Manage and Materials.ViewCost: nobody changes a cost they can't see.
        foreach (var client in new[] { none, viewer, manager })
        {
            using var cost = await SendAsync(client, HttpMethod.Put, $"/api/materials/{materialId}/cost", new { amount = 1500, currency = "ALL", version = 0 });
            await ProblemDetailsAssert.IsProblemAsync(cost, HttpStatusCode.Forbidden, "forbidden");
        }

        var version = Version(await GetJsonAsync(costs, $"/api/materials/{materialId}"));
        using (var allowedCost = await SendAsync(costs, HttpMethod.Put, $"/api/materials/{materialId}/cost", new { amount = 1500, currency = "ALL", version }))
        {
            Assert.Equal(HttpStatusCode.OK, allowedCost.StatusCode);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.materials"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.material_batches"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'material.cost_updated'"));
    }

    [Fact]
    public async Task CostsAreNeverReturnedOrAuditedVisiblyWithoutMaterialsViewCost()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni");
        await SetCostAsync(admin, id, 12345.67m, "EUR");
        await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.MaterialsView, Permissions.MaterialsManage, Permissions.PricesView, Permissions.AuditView));
        var tech = await SignInAsync("tech");

        foreach (var path in new[] { "/api/materials", $"/api/materials/{id}" })
        {
            using var response = await GetAsync(tech, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("cost", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("12345", text, StringComparison.Ordinal);
        }

        // Not echoed back after a change by someone without Materials.ViewCost, and the change keeps the cost.
        var version = Version(await GetJsonAsync(tech, $"/api/materials/{id}"));
        using (var update = await SendAsync(tech, HttpMethod.Put, $"/api/materials/{id}", MaterialUpdate("ZR-01", "Disk zirkoni 98 mm", version)))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            Assert.DoesNotContain("12345", await update.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var created = await SendAsync(tech, HttpMethod.Post, "/api/materials", MaterialBody("ZR-02", "Disk zirkoni 2")))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.DoesNotContain("cost", await created.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        var visible = await GetJsonAsync(admin, $"/api/materials/{id}");
        Assert.Equal(12345.67m, visible.GetProperty("cost").GetProperty("amount").GetDecimal());
        Assert.Equal("EUR", visible.GetProperty("cost").GetProperty("currency").GetString());
        var listed = (await GetJsonAsync(admin, "/api/materials?search=ZR-02")).GetProperty("items")[0];
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("cost").GetProperty("amount").ValueKind);

        // Audit: Audit.View (even with Prices.View) never reveals the cost; Materials.ViewCost does.
        var entry = (await GetJsonAsync(tech, "/api/audit?action=material.cost_updated")).GetProperty("items")[0];
        var hidden = entry.GetProperty("changes").GetString()!;
        Assert.DoesNotContain("12345", hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("EUR", hidden, StringComparison.Ordinal);
        Assert.Contains("amountChanged", hidden, StringComparison.Ordinal);
        Assert.Contains("12345.67", (await GetJsonAsync(admin, "/api/audit?action=material.cost_updated")).GetRawText(), StringComparison.Ordinal);

        // The other material entries never carry a cost at all.
        Assert.Equal(0L, await Database.ScalarAsync<long>(
            "SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'material' AND \"Action\" <> 'material.cost_updated' AND (strpos(\"Changes\"::text, '12345') > 0 OR \"Changes\" ?| array['cost', 'amount', 'currency'])"));
    }

    // ---- Materials --------------------------------------------------------------------------------------

    [Fact]
    public async Task AMaterialIsCreatedNormalizedActiveWithoutCostAndAudited()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var categoryId = await CreateCategoryAsync(admin, "Zirkon");
        var supplierId = await CreateSupplierAsync(admin, "Dental Depo");

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/materials", new
        {
            code = " zr-01 ", name = " Disk zirkoni ", unit = " g ", quantityDecimals = 1, minimumQuantity = 250.5m, categoryId, supplierId, tracksBatches = true,
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await JsonAsync(response);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal($"/api/materials/{id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal("ZR-01", created.GetProperty("code").GetString());
        Assert.Equal("Disk zirkoni", created.GetProperty("name").GetString());
        Assert.Equal("g", created.GetProperty("unit").GetString());
        Assert.Equal(1, created.GetProperty("quantityDecimals").GetInt32());
        Assert.Equal("250.5", created.GetProperty("minimumQuantity").GetRawText());
        Assert.Equal("Zirkon", created.GetProperty("category").GetProperty("name").GetString());
        Assert.Equal("Dental Depo", created.GetProperty("supplier").GetProperty("name").GetString());
        Assert.True(created.GetProperty("tracksBatches").GetBoolean());
        Assert.True(created.GetProperty("isActive").GetBoolean());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("cost").GetProperty("amount").ValueKind);
        Assert.Equal(JsonValueKind.Null, created.GetProperty("cost").GetProperty("currency").ValueKind);
        Assert.False(created.TryGetProperty("stock", out _));

        Assert.Equal(250.500m, await Database.ScalarAsync<decimal>("SELECT \"MinimumQuantity\" FROM inventory.materials"));
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "ActorUserId" = '{adminId}' AND "EntityId" = '{id}' AND "CorrelationId" IS NOT NULL
               AND "Changes"->>'code' = 'ZR-01' AND "Changes"->>'category' = 'Zirkon' AND "Changes"->>'supplier' = 'Dental Depo'
               AND ("Changes"->>'minimumQuantity')::numeric = 250.5 AND "Changes"->>'tracksBatches' = 'true'
            FROM audit.entries WHERE "Action" = 'material.created'
            """));
    }

    [Fact]
    public async Task InvalidMaterialsAreRejectedByFieldAndLeaveNoTrace()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using var response = await SendAsync(admin, HttpMethod.Post, "/api/materials", new { code = "Z R/1", name = " ", unit = "", quantityDecimals = 4 });
        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.Superset(new HashSet<string> { "code", "name", "unit", "quantityDecimals" }, problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToHashSet());

        foreach (var (decimals, minimum) in new[] { (0, 2.5m), (1, 2.55m), (3, 0.0005m), (3, -1m) })
        {
            using var badMinimum = await SendAsync(admin, HttpMethod.Post, "/api/materials", new { code = "ZR-01", name = "Disk", unit = "g", quantityDecimals = decimals, minimumQuantity = minimum });
            var minimumProblem = await ProblemDetailsAssert.IsProblemAsync(badMinimum, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(minimumProblem.GetProperty("errors").TryGetProperty("minimumQuantity", out _));
        }

        using (var unknownCategory = await SendAsync(admin, HttpMethod.Post, "/api/materials", MaterialBody("ZR-01", "Disk", categoryId: Guid.NewGuid())))
        {
            var categoryProblem = await ProblemDetailsAssert.IsProblemAsync(unknownCategory, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(categoryProblem.GetProperty("errors").TryGetProperty("categoryId", out _));
        }

        using (var unknownSupplier = await SendAsync(admin, HttpMethod.Post, "/api/materials", MaterialBody("ZR-01", "Disk", supplierId: Guid.NewGuid())))
        {
            var supplierProblem = await ProblemDetailsAssert.IsProblemAsync(unknownSupplier, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(supplierProblem.GetProperty("errors").TryGetProperty("supplierId", out _));
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.materials"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'material'"));
    }

    [Fact]
    public async Task MaterialCodesAreUniqueIgnoringCaseAndTheDatabaseEnforcesTheRules()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni");
        var otherId = await CreateMaterialAsync(admin, "PM-01", "PMMA");

        using (var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/materials", MaterialBody("zr-01", "Tjetër")))
        {
            await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "material_code_taken");
        }

        var other = await GetJsonAsync(admin, $"/api/materials/{otherId}");
        using (var rename = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{otherId}", MaterialUpdate("ZR-01", "PMMA", Version(other))))
        {
            await ProblemDetailsAssert.IsProblemAsync(rename, HttpStatusCode.Conflict, "material_code_taken");
        }

        const string Insert = "INSERT INTO inventory.materials (\"Id\", \"Code\", \"Name\", \"Unit\", \"QuantityDecimals\", \"MinimumQuantity\", \"TracksBatches\", \"IsActive\", \"CostAmount\", \"CostCurrency\") VALUES (gen_random_uuid(), ";
        foreach (var (values, state) in new[]
        {
            ("'ZR-01', 'X', 'g', 3, NULL, false, true, NULL, NULL)", PostgresErrorCodes.UniqueViolation),
            ("'zr-09', 'X', 'g', 3, NULL, false, true, NULL, NULL)", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', 'g', 4, NULL, false, true, NULL, NULL)", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', 'g', 0, 2.5, false, true, NULL, NULL)", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', 'g', 3, -1, false, true, NULL, NULL)", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', 'g', 3, NULL, false, true, 10, NULL)", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', 'g', 3, NULL, false, true, NULL, 'ALL')", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', 'g', 3, NULL, false, true, 10.5, 'ALL')", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', 'g', 3, NULL, false, true, -1, 'EUR')", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', 'g', 3, NULL, false, true, 10, 'USD')", PostgresErrorCodes.CheckViolation),
            ("'ZR-09', 'X', ' ', 3, NULL, false, true, NULL, NULL)", PostgresErrorCodes.CheckViolation),
        })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(Insert + values));
            Assert.Equal(state, exception.SqlState);
        }

        await Database.ExecuteAsync(Insert + "'ZR-09', 'X', 'g', 1, 2.5, false, true, 10.55, 'EUR')");
        Assert.Equal(3L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.materials"));
    }

    [Fact]
    public async Task TheListIsSearchedFilteredAndPagedOnTheServer()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var zirconia = await CreateCategoryAsync(admin, "Zirkon");
        var depo = await CreateSupplierAsync(admin, "Dental Depo");
        await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni 98", categoryId: zirconia, supplierId: depo);
        await CreateMaterialAsync(admin, "ZR-02", "Disk zirkoni 95", categoryId: zirconia);
        var gypsum = await CreateMaterialAsync(admin, "GP_01", "Gips klasa IV");
        await SetActiveAsync(admin, gypsum, false);

        Assert.Equal(["Disk zirkoni 95", "Disk zirkoni 98", "Gips klasa IV"], Names(await GetJsonAsync(admin, "/api/materials")));
        Assert.Equal(["Gips klasa IV"], Names(await GetJsonAsync(admin, "/api/materials?page=2&pageSize=2")));
        Assert.Equal(["Disk zirkoni 98"], Names(await GetJsonAsync(admin, "/api/materials?search=zr-01")));
        Assert.Equal(["Gips klasa IV"], Names(await GetJsonAsync(admin, "/api/materials?search=_")));
        Assert.Equal(["Disk zirkoni 95", "Disk zirkoni 98"], Names(await GetJsonAsync(admin, $"/api/materials?categoryId={zirconia}")));
        Assert.Equal(["Disk zirkoni 98"], Names(await GetJsonAsync(admin, $"/api/materials?supplierId={depo}")));
        Assert.Equal(["Gips klasa IV"], Names(await GetJsonAsync(admin, "/api/materials?isActive=false")));

        using var tooLarge = await GetAsync(admin, "/api/materials?pageSize=101");
        await ProblemDetailsAssert.IsProblemAsync(tooLarge, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task UpdatesAreAuditedAndAStaleVersionChangesNothing()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var zirconia = await CreateCategoryAsync(admin, "Zirkon");
        var id = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni");
        var version = Version(await GetJsonAsync(admin, $"/api/materials/{id}"));

        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{id}", new
        {
            code = "zr-02", name = "Disk zirkoni", unit = "g", quantityDecimals = 2, minimumQuantity = 5m, categoryId = zirconia, supplierId = (Guid?)null,
            tracksBatches = true, isActive = false, version,
        }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            var updated = await JsonAsync(update);
            Assert.Equal("ZR-02", updated.GetProperty("code").GetString());
            Assert.Equal("5.00", updated.GetProperty("minimumQuantity").GetRawText());
            Assert.False(updated.GetProperty("isActive").GetBoolean());
            Assert.True(updated.GetProperty("tracksBatches").GetBoolean());
        }

        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT "Changes"->'code'->>'from' = 'ZR-01' AND "Changes"->'code'->>'to' = 'ZR-02'
               AND "Changes"->'unit'->>'to' = 'g' AND "Changes"->'quantityDecimals'->>'to' = '2'
               AND "Changes"->'minimumQuantity'->>'from' IS NULL AND ("Changes"->'minimumQuantity'->>'to')::numeric = 5
               AND "Changes"->'category'->>'to' = 'Zirkon' AND "Changes"->'isActive'->>'to' = 'false'
               AND "Changes"->'tracksBatches'->>'to' = 'true' AND NOT ("Changes" ? 'name')
            FROM audit.entries WHERE "Action" = 'material.updated'
            """));

        using var stale = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{id}", MaterialUpdate("ZR-03", "Tjetër", version));
        await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        Assert.Equal("ZR-02", (await GetJsonAsync(admin, $"/api/materials/{id}")).GetProperty("code").GetString());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'material.updated'"));
    }

    // ---- Cost -------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheCostIsOptionalFollowsTheCurrencyScaleAndIsAudited()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni");

        var all = await SetCostAsync(admin, id, 15000m, "ALL");
        Assert.Equal("15000", all.GetProperty("cost").GetProperty("amount").GetRawText());
        Assert.Equal("ALL", all.GetProperty("cost").GetProperty("currency").GetString());

        var eur = await SetCostAsync(admin, id, 0m, "EUR");
        Assert.Equal(0m, eur.GetProperty("cost").GetProperty("amount").GetDecimal());
        Assert.Equal("EUR", eur.GetProperty("cost").GetProperty("currency").GetString());

        var removed = await SetCostAsync(admin, id, null, null);
        Assert.Equal(JsonValueKind.Null, removed.GetProperty("cost").GetProperty("amount").ValueKind);
        Assert.True(await Database.ScalarAsync<bool>("SELECT \"CostAmount\" IS NULL AND \"CostCurrency\" IS NULL FROM inventory.materials"));

        foreach (var (amount, currency, field) in new (decimal?, string?, string)[] { (1500.5m, "ALL", "amount"), (12.555m, "EUR", "amount"), (-1m, "EUR", "amount"), (10m, "USD", "currency"), (10m, null, "currency"), (null, "ALL", "currency") })
        {
            var version = Version(await GetJsonAsync(admin, $"/api/materials/{id}"));
            using var invalid = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{id}/cost", new { amount, currency, version });
            var problem = await ProblemDetailsAssert.IsProblemAsync(invalid, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
        }

        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT count(*) = 3
               AND bool_or("Changes"->'amount'->>'from' IS NULL AND ("Changes"->'amount'->>'to')::numeric = 15000 AND "Changes"->'currency'->>'to' = 'ALL')
               AND bool_or(("Changes"->'amount'->>'from')::numeric = 15000 AND ("Changes"->'amount'->>'to')::numeric = 0 AND "Changes"->'currency'->>'to' = 'EUR')
               AND bool_or(("Changes"->'amount'->>'from')::numeric = 0 AND "Changes"->'amount'->>'to' IS NULL AND "Changes"->'currency'->>'to' IS NULL)
            FROM audit.entries WHERE "Action" = 'material.cost_updated'
            """));
    }

    [Fact]
    public async Task ACostChangeUsesTheMaterialVersionAndConcurrentChangesLetOneWin()
    {
        await CreateAdministratorAsync("admin");
        var first = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var id = await CreateMaterialAsync(first, "ZR-01", "Disk zirkoni");
        var version = Version(await GetJsonAsync(first, $"/api/materials/{id}"));

        var responses = await Task.WhenAll(
            SendAsync(first, HttpMethod.Put, $"/api/materials/{id}/cost", new { amount = 1000, currency = "ALL", version }),
            SendAsync(second, HttpMethod.Put, $"/api/materials/{id}/cost", new { amount = 2000, currency = "ALL", version }));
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

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'material.cost_updated'"));

        // The cost change advanced the material's version: an edit based on the old one is stale.
        using var staleEdit = await SendAsync(first, HttpMethod.Put, $"/api/materials/{id}", MaterialUpdate("ZR-01", "Disk", version));
        await ProblemDetailsAssert.IsProblemAsync(staleEdit, HttpStatusCode.Conflict, "concurrency_conflict");
    }

    // ---- Batches ----------------------------------------------------------------------------------------

    [Fact]
    public async Task BatchesStoreLotAndExpiryAndExistOnlyForBatchTrackedMaterials()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var tracked = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni", tracksBatches: true);
        var other = await CreateMaterialAsync(admin, "ZR-02", "Disk zirkoni 2", tracksBatches: true);
        var untracked = await CreateMaterialAsync(admin, "GP-01", "Gips");

        using (var created = await SendAsync(admin, HttpMethod.Post, $"/api/materials/{tracked}/batches", new { lotNumber = " lot-2027-a ", expiryDate = "2027-05-31" }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var batch = await JsonAsync(created);
            Assert.Equal($"/api/materials/{tracked}/batches/{batch.GetProperty("id").GetGuid()}", created.Headers.Location?.AbsolutePath);
            Assert.Equal("lot-2027-a", batch.GetProperty("lotNumber").GetString());
            Assert.Equal("2027-05-31", batch.GetProperty("expiryDate").GetString());
            Assert.True(batch.GetProperty("isActive").GetBoolean());
        }

        await CreateBatchAsync(admin, tracked, "LOT-0", null);
        await CreateBatchAsync(admin, tracked, "LOT-B", new DateOnly(2026, 12, 1));
        // Lot numbers are unique per material ignoring case; another material may reuse one.
        await CreateBatchAsync(admin, other, "LOT-2027-A", null);

        using (var duplicate = await SendAsync(admin, HttpMethod.Post, $"/api/materials/{tracked}/batches", new { lotNumber = "LOT-2027-A" }))
        {
            await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "batch_lot_taken");
        }

        using (var notTracked = await SendAsync(admin, HttpMethod.Post, $"/api/materials/{untracked}/batches", new { lotNumber = "LOT-1" }))
        {
            await ProblemDetailsAssert.IsProblemAsync(notTracked, HttpStatusCode.Conflict, "material_not_batch_tracked");
        }

        using (var blank = await SendAsync(admin, HttpMethod.Post, $"/api/materials/{tracked}/batches", new { lotNumber = " " }))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(blank, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("lotNumber", out _));
        }

        using (var missingMaterial = await SendAsync(admin, HttpMethod.Post, $"/api/materials/{Guid.NewGuid()}/batches", new { lotNumber = "LOT-1" }))
        {
            await ProblemDetailsAssert.IsProblemAsync(missingMaterial, HttpStatusCode.NotFound, "not_found");
        }

        // By expiry date (without expiry last), then lot number.
        var batches = await GetJsonAsync(admin, $"/api/materials/{tracked}/batches");
        Assert.Equal(["LOT-B", "lot-2027-a", "LOT-0"], batches.EnumerateArray().Select(batch => batch.GetProperty("lotNumber").GetString()!).ToArray());
        Assert.True(await Database.ScalarAsync<bool>(
            $"""SELECT "ExpiryDate" = DATE '2027-05-31' FROM inventory.material_batches WHERE "MaterialId" = '{tracked}' AND "LotNumber" = 'lot-2027-a'"""));
        Assert.Equal(4L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'material_batch.created'"));
        Assert.True(await Database.ScalarAsync<bool>(
            $"""SELECT "Changes"->>'expiryDate' = '2027-05-31' AND "Changes"->>'lotNumber' = 'lot-2027-a' AND "Changes"->>'materialId' = '{tracked}' FROM audit.entries WHERE "Action" = 'material_batch.created' AND "Changes"->>'lotNumber' = 'lot-2027-a'"""));

        // A batch of another material is not found under this one.
        var otherBatch = (await GetJsonAsync(admin, $"/api/materials/{other}/batches"))[0].GetProperty("id").GetGuid();
        using var wrongParent = await GetAsync(admin, $"/api/materials/{tracked}/batches/{otherBatch}");
        await ProblemDetailsAssert.IsProblemAsync(wrongParent, HttpStatusCode.NotFound, "not_found");

        var duplicateRow = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(
            $"INSERT INTO inventory.material_batches (\"Id\", \"MaterialId\", \"LotNumber\", \"NormalizedLotNumber\", \"IsActive\") VALUES (gen_random_uuid(), '{tracked}', 'Lot-B', 'LOT-B', true)"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateRow.SqlState);
    }

    [Fact]
    public async Task BatchesAreUpdatedWithTheirVersionAndAudited()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni", tracksBatches: true);
        var batchId = await CreateBatchAsync(admin, materialId, "LOT-1", new DateOnly(2027, 1, 31));
        await CreateBatchAsync(admin, materialId, "LOT-2", null);
        var version = Version(await GetJsonAsync(admin, $"/api/materials/{materialId}/batches/{batchId}"));

        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{materialId}/batches/{batchId}", new { lotNumber = "LOT-1A", expiryDate = (string?)null, isActive = false, version }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            var updated = await JsonAsync(update);
            Assert.Equal("LOT-1A", updated.GetProperty("lotNumber").GetString());
            Assert.Equal(JsonValueKind.Null, updated.GetProperty("expiryDate").ValueKind);
            Assert.False(updated.GetProperty("isActive").GetBoolean());
        }

        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "Changes"->'lotNumber'->>'to' = 'LOT-1A' AND "Changes"->'expiryDate'->>'from' = '2027-01-31'
               AND "Changes"->'expiryDate'->>'to' IS NULL AND "Changes"->'isActive'->>'to' = 'false' AND "Changes"->>'materialId' = '{materialId}'
            FROM audit.entries WHERE "Action" = 'material_batch.updated'
            """));

        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{materialId}/batches/{batchId}", new { lotNumber = "LOT-9", isActive = true, version }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        var current = Version(await GetJsonAsync(admin, $"/api/materials/{materialId}/batches/{batchId}"));
        using (var taken = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{materialId}/batches/{batchId}", new { lotNumber = "lot-2", isActive = true, version = current }))
        {
            await ProblemDetailsAssert.IsProblemAsync(taken, HttpStatusCode.Conflict, "batch_lot_taken");
        }

        Assert.Equal(["LOT-2"], (await GetJsonAsync(admin, $"/api/materials/{materialId}/batches?isActive=true")).EnumerateArray().Select(batch => batch.GetProperty("lotNumber").GetString()!).ToArray());
    }

    [Fact]
    public async Task BatchTrackingCantBeTurnedOffWhileTheMaterialHasBatches()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var id = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni", tracksBatches: true);
        var batchId = await CreateBatchAsync(admin, id, "LOT-1", null);

        using (var off = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{id}", MaterialUpdate("ZR-01", "Disk zirkoni", Version(await GetJsonAsync(admin, $"/api/materials/{id}")), tracksBatches: false)))
        {
            await ProblemDetailsAssert.IsProblemAsync(off, HttpStatusCode.Conflict, "material_has_batches");
        }

        Assert.True(await Database.ScalarAsync<bool>("SELECT \"TracksBatches\" FROM inventory.materials"));

        // Without batches (none recorded yet, or the wrong ones removed) it can be turned off.
        using (var delete = await SendAsync(admin, HttpMethod.Delete, $"/api/materials/{id}/batches/{batchId}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        using var allowed = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{id}", MaterialUpdate("ZR-01", "Disk zirkoni", Version(await GetJsonAsync(admin, $"/api/materials/{id}")), tracksBatches: false));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'material_batch.deleted' AND \"EntityId\" = '{batchId}'"));
    }

    [Fact]
    public async Task ConcurrentBatchCreationAndTrackingShutdownNeverLeaveABatchOnAnUntrackedMaterial()
    {
        await CreateAdministratorAsync("admin");
        for (var round = 0; round < 5; round++)
        {
            var first = await SignInAsync("admin");
            var second = await SignInAsync("admin");
            var id = await CreateMaterialAsync(first, $"ZR-{round}", $"Disk {round}", tracksBatches: true);
            var version = Version(await GetJsonAsync(first, $"/api/materials/{id}"));

            var responses = await Task.WhenAll(
                SendAsync(first, HttpMethod.Post, $"/api/materials/{id}/batches", new { lotNumber = "LOT-1" }),
                SendAsync(second, HttpMethod.Put, $"/api/materials/{id}", MaterialUpdate($"ZR-{round}", $"Disk {round}", version, tracksBatches: false)));
            foreach (var response in responses)
            {
                response.Dispose();
            }

            // Exactly one outcome: either the batch exists and tracking stayed on, or tracking is off without batches.
            Assert.True(await Database.ScalarAsync<bool>(
                $"""
                SELECT (m."TracksBatches" AND count(b."Id") = 1) OR (NOT m."TracksBatches" AND count(b."Id") = 0)
                FROM inventory.materials m LEFT JOIN inventory.material_batches b ON b."MaterialId" = m."Id"
                WHERE m."Id" = '{id}' GROUP BY m."TracksBatches"
                """));
        }
    }

    // ---- History and deactivation -------------------------------------------------------------------------

    [Fact]
    public async Task MaterialsSuppliersAndBatchesWithHistoryAreNeverDeleted()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var supplierId = await CreateSupplierAsync(admin, "Dental Depo");
        var categoryId = await CreateCategoryAsync(admin, "Zirkon");
        var materialId = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni", tracksBatches: true, categoryId: categoryId, supplierId: supplierId);
        var batchId = await CreateBatchAsync(admin, materialId, "LOT-1", null);

        // Stands in for the T29 ledger: restricting references to the material and the batch.
        await Database.ExecuteAsync(
            $"""
            CREATE TABLE public.movement_stand_in (
                "MaterialId" uuid NOT NULL REFERENCES inventory.materials ("Id") ON DELETE RESTRICT,
                "BatchId" uuid NULL REFERENCES inventory.material_batches ("Id") ON DELETE RESTRICT,
                "Quantity" numeric(18,3) NOT NULL);
            INSERT INTO public.movement_stand_in VALUES ('{materialId}', '{batchId}', 2.5);
            """);

        foreach (var (path, code) in new[]
        {
            ($"/api/materials/{materialId}/batches/{batchId}", "batch_has_history"),
            ($"/api/materials/{materialId}", "material_has_history"),
            ($"/api/suppliers/{supplierId}", "supplier_has_history"),
            ($"/api/material-categories/{categoryId}", "material_category_in_use"),
        })
        {
            using var delete = await SendAsync(admin, HttpMethod.Delete, path);
            await ProblemDetailsAssert.IsProblemAsync(delete, HttpStatusCode.Conflict, code);
        }

        // Deactivation instead: the history stays untouched.
        await SetActiveAsync(admin, materialId, false);
        var batchVersion = Version(await GetJsonAsync(admin, $"/api/materials/{materialId}/batches/{batchId}"));
        using (var deactivateBatch = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{materialId}/batches/{batchId}", new { lotNumber = "LOT-1", isActive = false, version = batchVersion }))
        {
            Assert.Equal(HttpStatusCode.OK, deactivateBatch.StatusCode);
        }

        var supplierVersion = Version(await GetJsonAsync(admin, $"/api/suppliers/{supplierId}"));
        using (var deactivateSupplier = await SendAsync(admin, HttpMethod.Put, $"/api/suppliers/{supplierId}", new { name = "Dental Depo", isActive = false, version = supplierVersion }))
        {
            Assert.Equal(HttpStatusCode.OK, deactivateSupplier.StatusCode);
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.materials"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.material_batches"));
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.suppliers"));
        Assert.Equal(2.5m, await Database.ScalarAsync<decimal>("SELECT \"Quantity\" FROM public.movement_stand_in"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" IN ('material.deleted', 'material_batch.deleted', 'supplier.deleted', 'material_category.deleted')"));
    }

    [Fact]
    public async Task UnreferencedRowsAreDeletedAndAudited()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var supplierId = await CreateSupplierAsync(admin, "Gabim");
        var categoryId = await CreateCategoryAsync(admin, "Gabim");
        var materialId = await CreateMaterialAsync(admin, "ZR-01", "Gabim");

        foreach (var path in new[] { $"/api/materials/{materialId}", $"/api/suppliers/{supplierId}", $"/api/material-categories/{categoryId}" })
        {
            using var delete = await SendAsync(admin, HttpMethod.Delete, path);
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.materials"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.suppliers"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.material_categories"));
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'material.deleted' AND \"EntityId\" = '{materialId}' AND \"Changes\"->>'code' = 'ZR-01'"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" IN ('supplier.deleted', 'material_category.deleted')"));
        using var missing = await GetAsync(admin, $"/api/materials/{materialId}");
        await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.NotFound, "not_found");
    }

    // ---- Suppliers and categories -------------------------------------------------------------------------

    [Fact]
    public async Task SuppliersHaveUniqueNamesAndAnInactiveSupplierIsNotNewlyAssigned()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");

        using (var created = await SendAsync(admin, HttpMethod.Post, "/api/suppliers", new { name = " Dental Depo ", phone = " +355 69 000 0000 ", email = "info@depo.al", address = " " }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var supplier = await JsonAsync(created);
            Assert.Equal("Dental Depo", supplier.GetProperty("name").GetString());
            Assert.Equal("+355 69 000 0000", supplier.GetProperty("phone").GetString());
            Assert.Equal(JsonValueKind.Null, supplier.GetProperty("address").ValueKind);
        }

        var depo = (await GetJsonAsync(admin, "/api/suppliers?search=depo")).GetProperty("items")[0].GetProperty("id").GetGuid();
        using (var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/suppliers", new { name = "DENTAL DEPO" }))
        {
            await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "supplier_name_taken");
        }

        using (var invalid = await SendAsync(admin, HttpMethod.Post, "/api/suppliers", new { name = " ", email = "jo-email" }))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(invalid, HttpStatusCode.BadRequest, "validation_failed");
            Assert.Superset(new HashSet<string> { "name", "email" }, problem.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToHashSet());
        }

        var materialId = await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni", supplierId: depo);
        var version = Version(await GetJsonAsync(admin, $"/api/suppliers/{depo}"));
        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/suppliers/{depo}", new { name = "Dental Depo", phone = "+355 69 111 1111", email = "info@depo.al", isActive = false, version }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        // Contact data is audited only as "changed".
        Assert.True(await Database.ScalarAsync<bool>(
            """
            SELECT "Changes"->>'phoneChanged' = 'true' AND NOT ("Changes" ? 'emailChanged') AND "Changes"->'isActive'->>'to' = 'false'
               AND strpos("Changes"::text, '111') = 0
            FROM audit.entries WHERE "Action" = 'supplier.updated'
            """));
        Assert.Equal(["Dental Depo"], (await GetJsonAsync(admin, "/api/suppliers?isActive=false")).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!).ToArray());

        // A material keeps its (now inactive) supplier, but no material gets it newly.
        using (var keep = await SendAsync(admin, HttpMethod.Put, $"/api/materials/{materialId}", MaterialUpdate("ZR-01", "Disk zirkoni 98", Version(await GetJsonAsync(admin, $"/api/materials/{materialId}")), supplierId: depo)))
        {
            Assert.Equal(HttpStatusCode.OK, keep.StatusCode);
        }

        using (var assign = await SendAsync(admin, HttpMethod.Post, "/api/materials", MaterialBody("ZR-02", "Disk", supplierId: depo)))
        {
            await ProblemDetailsAssert.IsProblemAsync(assign, HttpStatusCode.Conflict, "supplier_inactive");
        }

        using var stale = await SendAsync(admin, HttpMethod.Put, $"/api/suppliers/{depo}", new { name = "Tjetër", isActive = true, version });
        await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
    }

    [Fact]
    public async Task CategoriesHaveUniqueNamesAndCountTheirMaterials()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var zirconia = await CreateCategoryAsync(admin, " Zirkon ");
        var empty = await CreateCategoryAsync(admin, "Të tjera");
        await CreateMaterialAsync(admin, "ZR-01", "Disk zirkoni", categoryId: zirconia);

        using (var duplicate = await SendAsync(admin, HttpMethod.Post, "/api/material-categories", new { name = "ZIRKON" }))
        {
            await ProblemDetailsAssert.IsProblemAsync(duplicate, HttpStatusCode.Conflict, "material_category_name_taken");
        }

        var categories = await GetJsonAsync(admin, "/api/material-categories");
        Assert.Equal(["Të tjera", "Zirkon"], categories.EnumerateArray().Select(category => category.GetProperty("name").GetString()!).ToArray());
        Assert.Equal(1, categories[1].GetProperty("materialCount").GetInt32());

        using (var rename = await SendAsync(admin, HttpMethod.Put, $"/api/material-categories/{empty}", new { name = "Gips", version = Version(categories[0]) }))
        {
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        }

        using (var stale = await SendAsync(admin, HttpMethod.Put, $"/api/material-categories/{empty}", new { name = "Gips 2", version = Version(categories[0]) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(stale, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'material_category.updated' AND \"Changes\"->'name'->>'to' = 'Gips'"));
    }

    // ---- Scope ------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheSchemaHasNoStockColumnOrBom()
    {
        await CreateAdministratorAsync("admin");

        // T29 adds only the movement ledger.
        Assert.Equal(
            "inventory_movements,material_batches,material_categories,materials,suppliers",
            await Database.ScalarAsync<string>("SELECT string_agg(table_name, ',' ORDER BY table_name) FROM information_schema.tables WHERE table_schema = 'inventory'"));

        // No reference between materials and products (no BOM, no automatic consumption); nothing outside
        // refers to inventory; the only outside references are the ledger's optional order and its author.
        Assert.Equal(
            "inventory_movements->identity.users,inventory_movements->orders.orders",
            await Database.ScalarAsync<string>(
                """
                SELECT string_agg(DISTINCT tc.table_name || '->' || ccu.table_schema || '.' || ccu.table_name, ',')
                FROM information_schema.table_constraints tc
                JOIN information_schema.constraint_column_usage ccu ON ccu.constraint_name = tc.constraint_name AND ccu.constraint_schema = tc.constraint_schema
                WHERE tc.constraint_type = 'FOREIGN KEY'
                  AND ((tc.table_schema = 'inventory' AND ccu.table_schema <> 'inventory') OR (tc.table_schema <> 'inventory' AND ccu.table_schema = 'inventory'))
                """));

        // Stock is derived from the ledger, never stored.
        Assert.Equal(0L, await Database.ScalarAsync<long>(
            "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'inventory' AND (column_name ILIKE '%stock%' OR column_name ILIKE '%balance%' OR column_name ILIKE '%product%')"));
    }

    // ---- Helpers ----------------------------------------------------------------------------------------

    private static uint Version(JsonElement element) => element.GetProperty("version").GetUInt32();

    private static object MaterialBody(string code, string name, bool tracksBatches = false, Guid? categoryId = null, Guid? supplierId = null) =>
        new { code, name, unit = "copë", quantityDecimals = 0, minimumQuantity = (decimal?)null, categoryId, supplierId, tracksBatches };

    private static object MaterialUpdate(string code, string name, uint version, bool tracksBatches = true, bool isActive = true, Guid? supplierId = null) =>
        new { code, name, unit = "copë", quantityDecimals = 0, minimumQuantity = (decimal?)null, categoryId = (Guid?)null, supplierId, tracksBatches, isActive, version };

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string name)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/material-categories", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateSupplierAsync(HttpClient client, string name)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/suppliers", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateMaterialAsync(HttpClient client, string code, string name, bool tracksBatches = false, Guid? categoryId = null, Guid? supplierId = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/materials", MaterialBody(code, name, tracksBatches, categoryId, supplierId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateBatchAsync(HttpClient client, Guid materialId, string lotNumber, DateOnly? expiryDate)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/materials/{materialId}/batches", new { lotNumber, expiryDate });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> SetCostAsync(HttpClient client, Guid id, decimal? amount, string? currency)
    {
        var version = Version(await GetJsonAsync(client, $"/api/materials/{id}"));
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/materials/{id}/cost", new { amount, currency, version });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task SetActiveAsync(HttpClient client, Guid id, bool isActive)
    {
        var current = await GetJsonAsync(client, $"/api/materials/{id}");
        JsonElement category = current.GetProperty("category"), supplier = current.GetProperty("supplier");
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/materials/{id}", new
        {
            code = current.GetProperty("code").GetString(),
            name = current.GetProperty("name").GetString(),
            unit = current.GetProperty("unit").GetString(),
            quantityDecimals = current.GetProperty("quantityDecimals").GetInt32(),
            minimumQuantity = (decimal?)null,
            categoryId = category.ValueKind == JsonValueKind.Null ? (Guid?)null : category.GetProperty("id").GetGuid(),
            supplierId = supplier.ValueKind == JsonValueKind.Null ? (Guid?)null : supplier.GetProperty("id").GetGuid(),
            tracksBatches = current.GetProperty("tracksBatches").GetBoolean(),
            isActive,
            version = Version(current),
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string[] Names(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];
}
