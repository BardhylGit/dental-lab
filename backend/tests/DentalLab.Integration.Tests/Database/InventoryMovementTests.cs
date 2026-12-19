using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The inventory ledger (T29, D017) against real PostgreSQL: immutable StockIn/StockOut/Adjustment movements,
/// stock derived from the ledger per material and per batch and never negative (also under concurrency and
/// for writers that bypass the service), exact quantity precision, atomic idempotent recording, material
/// configuration changes against recorded history, order references, Inventory.View/Manage, audit and no cost.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class InventoryMovementTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private const string Movements = "/api/inventory/movements";

    // ---- Permissions --------------------------------------------------------------------------------------

    [Fact]
    public async Task InventoryEndpointsRequireTheirPermissionsAndNeverShowACost()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "ZR-01");
        await SetCostAsync(admin, materialId, 12345.67m);
        var movement = await RecordOkAsync(admin, StockIn(materialId, 10m));
        await CreateUserAsync("none", await CreateRoleAsync("Pa magazinë", [.. Permissions.All.Where(permission => !permission.StartsWith("Inventory.", StringComparison.Ordinal))]));
        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues", Permissions.InventoryView));
        await CreateUserAsync("manager", await CreateRoleAsync("Magazinier", Permissions.InventoryManage));
        var none = await SignInAsync("none");
        var viewer = await SignInAsync("viewer");
        var manager = await SignInAsync("manager");

        string[] reads = [Movements, $"{Movements}/{Id(movement)}", "/api/inventory/stock", $"/api/inventory/stock/{materialId}"];
        using (var anonymous = await GetAsync(NewClient(), Movements))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        foreach (var path in reads)
        {
            foreach (var client in new[] { none, manager })
            {
                using var forbidden = await GetAsync(client, path);
                await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
            }

            // Inventory.View alone is enough to read movements and stock; the material's cost never appears.
            using var allowed = await GetAsync(viewer, path);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            var text = await allowed.Content.ReadAsStringAsync();
            Assert.DoesNotContain("cost", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("12345", text, StringComparison.Ordinal);
        }

        foreach (var client in new[] { none, viewer })
        {
            using var forbidden = await SendKeyedAsync(client, StockIn(materialId, 1m), Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
        }

        using (var created = await SendKeyedAsync(manager, StockOut(materialId, 1m), Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.DoesNotContain("cost", await created.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        // The Idempotency-Key header is required and must be a UUID.
        foreach (var key in new string?[] { null, "abc", Guid.Empty.ToString() })
        {
            using var invalid = await SendRawAsync(admin, StockIn(materialId, 1m), key, await AuthTestSupport.GetAntiforgeryTokenAsync(admin));
            await ProblemDetailsAssert.IsProblemAsync(invalid, HttpStatusCode.BadRequest, "validation_failed");
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.inventory_movements"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'inventory_movement.recorded' AND strpos(\"Changes\"::text, '12345') > 0"));
    }

    // ---- Ledger and derived stock ----------------------------------------------------------------------

    [Fact]
    public async Task StockIsTheSumOfImmutableSignedMovementsAndIsNeverNegative()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "GP-01", name: "Gips klasa IV", unit: "kg", decimals: 3, minimum: 5m);
        var otherId = await CreateMaterialAsync(admin, "ZR-01", name: "Disk zirkoni");

        using (var response = await SendKeyedAsync(admin, StockIn(materialId, 10.5m, reason: "  Furnizim  "), Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = await JsonAsync(response);
            Assert.Equal($"{Movements}/{Id(created)}", response.Headers.Location?.AbsolutePath);
            Assert.Equal("StockIn", created.GetProperty("type").GetString());
            Assert.Equal("10.500", created.GetProperty("quantity").GetRawText());
            Assert.Equal("GP-01", created.GetProperty("material").GetProperty("code").GetString());
            Assert.Equal("kg", created.GetProperty("material").GetProperty("unit").GetString());
            Assert.Equal("Furnizim", created.GetProperty("reason").GetString());
            Assert.Equal(JsonValueKind.Null, created.GetProperty("batch").ValueKind);
            Assert.Equal(JsonValueKind.Null, created.GetProperty("order").ValueKind);
            Assert.Equal(adminId, created.GetProperty("createdByUserId").GetGuid());
            // Defaults to today's business date (Europe/Tirane), within a day of UTC.
            var date = DateOnly.ParseExact(created.GetProperty("movementDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            Assert.InRange(date.DayNumber - DateOnly.FromDateTime(DateTime.UtcNow).DayNumber, 0, 1);
        }

        var stockOut = await RecordOkAsync(admin, StockOut(materialId, 2.25m));
        Assert.Equal("-2.250", stockOut.GetProperty("quantity").GetRawText());
        await RecordOkAsync(admin, Adjustment(materialId, -0.125m, "Numërim fizik"));
        await RecordOkAsync(admin, StockIn(otherId, 3m));

        var stock = await GetJsonAsync(admin, $"/api/inventory/stock/{materialId}");
        Assert.Equal("8.125", stock.GetProperty("stock").GetProperty("quantity").GetRawText());
        Assert.Equal("5.000", stock.GetProperty("stock").GetProperty("minimumQuantity").GetRawText());
        Assert.False(stock.GetProperty("stock").GetProperty("belowMinimum").GetBoolean());
        Assert.Equal(0, stock.GetProperty("batches").GetArrayLength());

        // More than the stock is refused, for the material as a whole; nothing is written.
        foreach (var refused in new[] { StockOut(materialId, 8.126m), Adjustment(materialId, -9m, "Humbje") })
        {
            using var response = await SendKeyedAsync(admin, refused, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "insufficient_stock");
        }

        await RecordOkAsync(admin, StockOut(materialId, 4m));
        await RecordOkAsync(admin, Adjustment(materialId, -4.125m, "Skaduar")); // down to exactly zero
        await RecordOkAsync(admin, Adjustment(materialId, 4.125m, "Gabim numërimi")); // a correction is a new movement

        Assert.Equal(4.125m, await Database.ScalarAsync<decimal>($"SELECT sum(\"Quantity\") FROM inventory.inventory_movements WHERE \"MaterialId\" = '{materialId}'"));
        var list = await GetJsonAsync(admin, "/api/inventory/stock?belowMinimum=true");
        Assert.Equal(["GP-01"], Codes(list));
        Assert.Equal("4.125", list.GetProperty("items")[0].GetProperty("quantity").GetRawText());
        Assert.True(list.GetProperty("items")[0].GetProperty("belowMinimum").GetBoolean());
        Assert.Equal(["ZR-01"], Codes(await GetJsonAsync(admin, "/api/inventory/stock?belowMinimum=false")));
        Assert.Equal(["ZR-01", "GP-01"], Codes(await GetJsonAsync(admin, "/api/inventory/stock?search=i&pageSize=5"))); // by name
        Assert.Equal(["ZR-01"], Codes(await GetJsonAsync(admin, "/api/inventory/stock?search=zr-")));

        // Movements: newest first, signed, filtered and paged on the server.
        var movements = await GetJsonAsync(admin, $"{Movements}?materialId={materialId}");
        Assert.Equal(6, movements.GetProperty("totalCount").GetInt32());
        Assert.Equal(
            ["4.125", "-4.125", "-4.000", "-0.125", "-2.250", "10.500"],
            movements.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("quantity").GetRawText()).ToArray());
        Assert.Equal(3, (await GetJsonAsync(admin, $"{Movements}?materialId={materialId}&type=Adjustment")).GetProperty("totalCount").GetInt32());
        Assert.Equal(7, (await GetJsonAsync(admin, $"{Movements}?dateFrom=2000-01-01")).GetProperty("totalCount").GetInt32());
        Assert.Equal(0, (await GetJsonAsync(admin, $"{Movements}?dateTo=2000-01-01")).GetProperty("totalCount").GetInt32());
        Assert.Equal(2, (await GetJsonAsync(admin, $"{Movements}?pageSize=2")).GetProperty("items").GetArrayLength());
        using (var badFilter = await GetAsync(admin, $"{Movements}?type=Transfer"))
        {
            await ProblemDetailsAssert.IsProblemAsync(badFilter, HttpStatusCode.BadRequest, "validation_failed");
        }

        using (var missing = await GetAsync(admin, $"/api/inventory/stock/{Guid.NewGuid()}"))
        {
            await ProblemDetailsAssert.IsProblemAsync(missing, HttpStatusCode.NotFound, "not_found");
        }

        // One audit entry per movement, with its references and signed quantity.
        Assert.Equal(7L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'inventory_movement.recorded' AND \"EntityType\" = 'inventory_movement'"));
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "ActorUserId" = '{adminId}' AND "EntityId" = '{Id(stockOut)}' AND "Changes"->>'type' = 'StockOut'
               AND "Changes"->>'materialId' = '{materialId}' AND "Changes"->>'materialCode' = 'GP-01'
               AND ("Changes"->>'quantity')::numeric = -2.25 AND "Changes"->>'movementDate' IS NOT NULL
            FROM audit.entries WHERE "EntityId" = '{Id(stockOut)}'
            """));
        await CreateUserAsync("auditor", await CreateRoleAsync("Auditor", Permissions.AuditView));
        var entries = await GetJsonAsync(await SignInAsync("auditor"), "/api/audit?action=inventory_movement.recorded");
        Assert.Equal(7, entries.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task QuantitiesKeepTheirExactPrecisionAndAreNeverRounded()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var pieces = await CreateMaterialAsync(admin, "PC-01", decimals: 0);
        var grams = await CreateMaterialAsync(admin, "GR-01", unit: "g", decimals: 2);
        var litres = await CreateMaterialAsync(admin, "LT-01", unit: "l", decimals: 3);

        foreach (var (materialId, quantity) in new[] { (pieces, 1.5m), (grams, 1.255m), (grams, 0.001m) })
        {
            using var response = await SendKeyedAsync(admin, StockIn(materialId, quantity), Guid.NewGuid());
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("quantity", out _));
        }

        using (var tooPrecise = await SendKeyedAsync(admin, StockIn(litres, 0.0005m), Guid.NewGuid()))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(tooPrecise, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("quantity", out _));
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.inventory_movements"));

        Assert.Equal("7", (await RecordOkAsync(admin, StockIn(pieces, 7m))).GetProperty("quantity").GetRawText());
        Assert.Equal("1.25", (await RecordOkAsync(admin, StockIn(grams, 1.25m))).GetProperty("quantity").GetRawText());
        Assert.Equal("0.001", (await RecordOkAsync(admin, StockIn(litres, 0.001m))).GetProperty("quantity").GetRawText());
        Assert.Equal("-0.001", (await RecordOkAsync(admin, StockOut(litres, 0.001m))).GetProperty("quantity").GetRawText());
        Assert.Equal("999999999999.999", (await RecordOkAsync(admin, StockIn(litres, 999999999999.999m))).GetProperty("quantity").GetRawText());

        Assert.Equal("1.250|0.001|-0.001|999999999999.999", await Database.ScalarAsync<string>(
            $"SELECT string_agg(\"Quantity\"::text, '|' ORDER BY \"CreatedAt\") FROM inventory.inventory_movements WHERE \"MaterialId\" IN ('{grams}', '{litres}')"));
        Assert.Equal("999999999999.999", (await GetJsonAsync(admin, $"/api/inventory/stock/{litres}")).GetProperty("stock").GetProperty("quantity").GetRawText());
    }

    // ---- Batches -----------------------------------------------------------------------------------------

    [Fact]
    public async Task BatchTrackedMaterialsNeedTheirOwnBatchAndEveryBatchStaysNonNegative()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "ZR-01", tracksBatches: true);
        var lotA = await CreateBatchAsync(admin, materialId, "LOT-A", new DateOnly(2027, 5, 31));
        var lotB = await CreateBatchAsync(admin, materialId, "LOT-B", null);
        var otherId = await CreateMaterialAsync(admin, "ZR-02", tracksBatches: true);
        var otherLot = await CreateBatchAsync(admin, otherId, "LOT-C", null);
        var untracked = await CreateMaterialAsync(admin, "GP-01");

        foreach (var body in new[] { StockIn(materialId, 1m), StockIn(materialId, 1m, batchId: otherLot), StockIn(materialId, 1m, batchId: Guid.NewGuid()), StockIn(untracked, 1m, batchId: lotA) })
        {
            using var response = await SendKeyedAsync(admin, body, Guid.NewGuid());
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("batchId", out _));
        }

        var stockIn = await RecordOkAsync(admin, StockIn(materialId, 5m, batchId: lotA));
        Assert.Equal("LOT-A", stockIn.GetProperty("batch").GetProperty("lotNumber").GetString());
        Assert.Equal("2027-05-31", stockIn.GetProperty("batch").GetProperty("expiryDate").GetString());
        await RecordOkAsync(admin, StockIn(materialId, 3m, batchId: lotB));

        // The material has 8, but LOT-A only 5: the batch decides.
        using (var tooMuch = await SendKeyedAsync(admin, StockOut(materialId, 6m, batchId: lotA), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(tooMuch, HttpStatusCode.Conflict, "insufficient_batch_stock");
        }

        await RecordOkAsync(admin, StockOut(materialId, 5m, batchId: lotA));
        var stock = await GetJsonAsync(admin, $"/api/inventory/stock/{materialId}");
        Assert.Equal("3", stock.GetProperty("stock").GetProperty("quantity").GetRawText());
        Assert.Equal(
            ["LOT-A:0", "LOT-B:3"],
            stock.GetProperty("batches").EnumerateArray().Select(batch => $"{batch.GetProperty("lotNumber").GetString()}:{batch.GetProperty("quantity").GetRawText()}").ToArray());
        Assert.Equal(1, (await GetJsonAsync(admin, $"{Movements}?batchId={lotB}")).GetProperty("totalCount").GetInt32());

        // An inactive batch or material only gives out what is left.
        await UpdateBatchAsync(admin, materialId, lotB, isActive: false);
        using (var intoInactiveBatch = await SendKeyedAsync(admin, StockIn(materialId, 1m, batchId: lotB), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(intoInactiveBatch, HttpStatusCode.Conflict, "batch_inactive");
        }

        await RecordOkAsync(admin, StockOut(materialId, 1m, batchId: lotB));
        await RecordOkAsync(admin, Adjustment(materialId, -1m, "Dëmtuar", batchId: lotB));

        await RecordOkAsync(admin, StockIn(untracked, 2m));
        await UpdateMaterialAsync(admin, untracked, isActive: false);
        foreach (var body in new[] { StockIn(untracked, 1m), Adjustment(untracked, 1m, "Numërim") })
        {
            using var response = await SendKeyedAsync(admin, body, Guid.NewGuid());
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "material_inactive");
        }

        await RecordOkAsync(admin, StockOut(untracked, 2m));
        Assert.Equal(0m, await Database.ScalarAsync<decimal>($"SELECT sum(\"Quantity\") FROM inventory.inventory_movements WHERE \"MaterialId\" = '{untracked}'"));
    }

    // ---- Orders and validation -----------------------------------------------------------------------

    [Fact]
    public async Task AStockOutMayReferenceAnExistingOrderThatIsNotCancelled()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "ZR-01");
        await RecordOkAsync(admin, StockIn(materialId, 10m));
        var order = await CreateOrderAsync(admin);
        var orderId = Id(order);

        var linked = await RecordOkAsync(admin, StockOut(materialId, 2m, orderId: orderId));
        Assert.Equal(orderId, linked.GetProperty("order").GetProperty("id").GetGuid());
        Assert.Equal(order.GetProperty("number").GetString(), linked.GetProperty("order").GetProperty("number").GetString());
        Assert.Equal(1, (await GetJsonAsync(admin, $"{Movements}?orderId={orderId}")).GetProperty("totalCount").GetInt32());
        Assert.True(await Database.ScalarAsync<bool>(
            $"SELECT \"Changes\"->>'orderId' = '{orderId}' AND \"Changes\"->>'orderNumber' = '{order.GetProperty("number").GetString()}' FROM audit.entries WHERE \"EntityId\" = '{Id(linked)}'"));

        using (var unknown = await SendKeyedAsync(admin, StockOut(materialId, 1m, orderId: Guid.NewGuid()), Guid.NewGuid()))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(unknown, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("orderId", out _));
        }

        using (var notStockOut = await SendKeyedAsync(admin, StockIn(materialId, 1m) with { OrderId = orderId }, Guid.NewGuid()))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(notStockOut, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty("orderId", out _));
        }

        using (var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{orderId}/cancel", new { reason = "Klienti e anuloi", version = Version(order) }))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        using (var cancelled = await SendKeyedAsync(admin, StockOut(materialId, 1m, orderId: orderId), Guid.NewGuid()))
        {
            await ProblemDetailsAssert.IsProblemAsync(cancelled, HttpStatusCode.Conflict, "movement_order_cancelled");
        }

        // The recorded movement keeps its reference to the (now cancelled) order.
        Assert.Equal(orderId, (await GetJsonAsync(admin, $"{Movements}/{Id(linked)}")).GetProperty("order").GetProperty("id").GetGuid());
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.inventory_movements"));
    }

    [Fact]
    public async Task InvalidMovementsAreRejectedByFieldAndLeaveNoTrace()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "ZR-01");
        var future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);

        var invalid = new (MovementBody Body, string Field)[]
        {
            (StockIn(materialId, 1m) with { Type = "Transfer" }, "type"),
            (StockIn(materialId, 0m), "quantity"),
            (StockOut(materialId, -1m), "quantity"),
            (Adjustment(materialId, 0m, "x"), "quantity"),
            (Adjustment(materialId, 1m, null), "reason"),
            (Adjustment(materialId, 1m, "   "), "reason"),
            (StockIn(materialId, 1m, reason: new string('r', 501)), "reason"),
            (StockIn(Guid.NewGuid(), 1m), "materialId"),
            (StockIn(materialId, 1m) with { MovementDate = future.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }, "movementDate"),
            (StockIn(materialId, 1m) with { MovementDate = "1999-12-31" }, "movementDate"),
        };
        foreach (var (body, field) in invalid)
        {
            using var response = await SendKeyedAsync(admin, body, Guid.NewGuid());
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), field);
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.inventory_movements"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"EntityType\" = 'inventory_movement'"));

        // A past business date is kept as given.
        var backdated = await RecordOkAsync(admin, StockIn(materialId, 1m) with { MovementDate = "2026-01-15" });
        Assert.Equal("2026-01-15", backdated.GetProperty("movementDate").GetString());
    }

    // ---- Idempotency, concurrency and rollback ---------------------------------------------------------

    [Fact]
    public async Task ARetryReturnsTheOriginalMovementAndAReusedKeyIsRefused()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        await CreateUserAsync("clerk", await CreateRoleAsync("Magazinier", Permissions.InventoryManage, Permissions.InventoryView));
        var clerk = await SignInAsync("clerk");
        var materialId = await CreateMaterialAsync(admin, "GR-01", unit: "g", decimals: 3);
        var key = Guid.NewGuid();

        var first = await RecordOkAsync(admin, StockIn(materialId, 2.5m, reason: "Furnizim"), key);
        // The same request (equal after normalization) returns the original.
        var retry = await RecordOkAsync(admin, StockIn(materialId, 2.500m, reason: " Furnizim "), key);
        Assert.Equal(first.GetRawText(), retry.GetRawText());

        foreach (var (client, body) in new[]
        {
            (admin, StockIn(materialId, 3m, reason: "Furnizim")),
            (admin, StockOut(materialId, 2.5m, reason: "Furnizim")),
            (clerk, StockIn(materialId, 2.5m, reason: "Furnizim")),
        })
        {
            using var reused = await SendKeyedAsync(client, body, key);
            await ProblemDetailsAssert.IsProblemAsync(reused, HttpStatusCode.Conflict, "idempotency_key_reused");
        }

        // Concurrent identical requests (a double click) record one movement.
        var concurrentKey = Guid.NewGuid();
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(admin);
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendRawAsync(admin, StockIn(materialId, 1m), concurrentKey.ToString(), token)));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            var ids = new HashSet<Guid>();
            foreach (var response in responses)
            {
                ids.Add(Id(await JsonAsync(response)));
            }

            Assert.Single(ids);
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.inventory_movements"));
        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'inventory_movement.recorded'"));
        Assert.Equal(3.5m, await Database.ScalarAsync<decimal>("SELECT sum(\"Quantity\") FROM inventory.inventory_movements"));
    }

    [Fact]
    public async Task ConcurrentStockOutsNeverOverdrawAMaterialOrABatch()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "GP-01");
        await RecordOkAsync(admin, StockIn(materialId, 10m));
        var tokens = new[] { await AuthTestSupport.GetAntiforgeryTokenAsync(admin), await AuthTestSupport.GetAntiforgeryTokenAsync(second) };

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(index =>
            SendRawAsync(index % 2 == 0 ? admin : second, StockOut(materialId, 3m), Guid.NewGuid().ToString(), tokens[index % 2])));
        try
        {
            Assert.Equal(3, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
            foreach (var refused in responses.Where(response => response.StatusCode != HttpStatusCode.Created))
            {
                await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, "insufficient_stock");
            }
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(1m, await Database.ScalarAsync<decimal>($"SELECT sum(\"Quantity\") FROM inventory.inventory_movements WHERE \"MaterialId\" = '{materialId}'"));

        // Per batch: LOT-A has 5 of the material's 10; only one of four 3-unit stock-outs from it fits.
        var tracked = await CreateMaterialAsync(admin, "ZR-01", tracksBatches: true);
        var lotA = await CreateBatchAsync(admin, tracked, "LOT-A", null);
        var lotB = await CreateBatchAsync(admin, tracked, "LOT-B", null);
        await RecordOkAsync(admin, StockIn(tracked, 5m, batchId: lotA));
        await RecordOkAsync(admin, StockIn(tracked, 5m, batchId: lotB));

        var batchResponses = await Task.WhenAll(Enumerable.Range(0, 4).Select(index =>
            SendRawAsync(index % 2 == 0 ? admin : second, StockOut(tracked, 3m, batchId: lotA), Guid.NewGuid().ToString(), tokens[index % 2])));
        try
        {
            Assert.Single(batchResponses, response => response.StatusCode == HttpStatusCode.Created);
            foreach (var refused in batchResponses.Where(response => response.StatusCode != HttpStatusCode.Created))
            {
                await ProblemDetailsAssert.IsProblemAsync(refused, HttpStatusCode.Conflict, "insufficient_batch_stock");
            }
        }
        finally
        {
            DisposeAll(batchResponses);
        }

        Assert.Equal("LOT-A:2.000|LOT-B:5.000", await Database.ScalarAsync<string>(
            $"""
            SELECT string_agg(b."LotNumber" || ':' || coalesce(s.total, 0), '|' ORDER BY b."LotNumber")
            FROM inventory.material_batches b
            LEFT JOIN (SELECT "BatchId", sum("Quantity") AS total FROM inventory.inventory_movements GROUP BY "BatchId") s ON s."BatchId" = b."Id"
            WHERE b."MaterialId" = '{tracked}'
            """));
    }

    [Fact]
    public async Task AFailedRecordingRollsBackEverythingAndKeepsTheKeyUnused()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "GP-01");
        var key = Guid.NewGuid();

        // A test-only trigger makes the audit insert fail after the movement was written.
        await Database.ExecuteAsync(
            """
            CREATE FUNCTION audit.t29_fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 't29 forced failure'; END $$;
            CREATE TRIGGER t29_fail BEFORE INSERT ON audit.entries FOR EACH ROW WHEN (NEW."Action" LIKE 'inventory_movement.%') EXECUTE FUNCTION audit.t29_fail();
            """);
        using (var failed = await SendKeyedAsync(admin, StockIn(materialId, 4m), key))
        {
            await ProblemDetailsAssert.IsProblemAsync(failed, HttpStatusCode.InternalServerError, "internal_error");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.inventory_movements"));
        Assert.Equal("0", (await GetJsonAsync(admin, $"/api/inventory/stock/{materialId}")).GetProperty("stock").GetProperty("quantity").GetRawText());

        await Database.ExecuteAsync("DROP TRIGGER t29_fail ON audit.entries; DROP FUNCTION audit.t29_fail();");

        var recorded = await RecordOkAsync(admin, StockIn(materialId, 4m), key);
        Assert.Equal("4", recorded.GetProperty("quantity").GetRawText());
        Assert.Equal(1L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" = 'inventory_movement.recorded'"));
    }

    // ---- Material configuration against history -------------------------------------------------------

    [Fact]
    public async Task TrackingUnitAndIncompatiblePrecisionCantChangeOnceMovementsExist()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var materialId = await CreateMaterialAsync(admin, "GR-01", unit: "g", decimals: 3);
        var unused = await CreateMaterialAsync(admin, "GR-02", unit: "g", decimals: 3);
        await RecordOkAsync(admin, StockIn(materialId, 1.25m));

        foreach (var (change, code) in new (Func<Task<HttpResponseMessage>> Change, string Code)[]
        {
            (() => SendUpdateAsync(admin, materialId, tracksBatches: true), "material_has_movements"),
            (() => SendUpdateAsync(admin, materialId, unit: "kg"), "material_has_movements"),
            (() => SendUpdateAsync(admin, materialId, decimals: 1), "material_quantity_decimals_incompatible"),
            (() => SendUpdateAsync(admin, materialId, decimals: 0), "material_quantity_decimals_incompatible"),
        })
        {
            using var response = await change();
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, code);
        }

        Assert.Equal("g|3|f", await Database.ScalarAsync<string>($"SELECT \"Unit\" || '|' || \"QuantityDecimals\" || '|' || \"TracksBatches\"::text::char FROM inventory.materials WHERE \"Id\" = '{materialId}'"));

        // A reduction every recorded quantity already fits, an increase and other edits are allowed.
        await UpdateMaterialAsync(admin, materialId, decimals: 2);
        await UpdateMaterialAsync(admin, materialId, decimals: 3, name: "Gips i ri");
        await UpdateMaterialAsync(admin, materialId, isActive: false);
        // Without movements anything may still change.
        await UpdateMaterialAsync(admin, unused, unit: "kg", decimals: 0, tracksBatches: true);

        // Deleting a material or a batch with movements is refused: deactivate instead.
        var tracked = await CreateMaterialAsync(admin, "ZR-01", tracksBatches: true);
        var lot = await CreateBatchAsync(admin, tracked, "LOT-1", null);
        await RecordOkAsync(admin, StockIn(tracked, 1m, batchId: lot));
        foreach (var (path, code) in new[]
        {
            ($"/api/materials/{materialId}", "material_has_history"),
            ($"/api/materials/{tracked}/batches/{lot}", "batch_has_history"),
            ($"/api/materials/{tracked}", "material_has_history"),
        })
        {
            using var delete = await SendAsync(admin, HttpMethod.Delete, path);
            await ProblemDetailsAssert.IsProblemAsync(delete, HttpStatusCode.Conflict, code);
        }

        Assert.Equal(2L, await Database.ScalarAsync<long>("SELECT count(*) FROM inventory.inventory_movements"));
    }

    [Fact]
    public async Task ConcurrentConfigurationChangesAndMovementsStayConsistent()
    {
        await CreateAdministratorAsync("admin");
        var first = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var tokens = new[] { await AuthTestSupport.GetAntiforgeryTokenAsync(first), await AuthTestSupport.GetAntiforgeryTokenAsync(second) };

        for (var round = 0; round < 4; round++)
        {
            // Turning batch tracking on against a movement without a batch.
            var tracking = await CreateMaterialAsync(first, $"TR-{round}");
            var trackingUpdate = await UpdateBodyAsync(first, tracking, tracksBatches: true);
            DisposeAll(await Task.WhenAll(
                SendRawAsync(first, StockIn(tracking, 1m), Guid.NewGuid().ToString(), tokens[0]),
                SendRawAsync(second, HttpMethod.Put, $"/api/materials/{tracking}", trackingUpdate, tokens[1])));

            Assert.True(await Database.ScalarAsync<bool>(
                $"""
                SELECT (NOT m."TracksBatches" AND count(v."Id") = 1) OR (m."TracksBatches" AND count(v."Id") = 0)
                FROM inventory.materials m LEFT JOIN inventory.inventory_movements v ON v."MaterialId" = m."Id"
                WHERE m."Id" = '{tracking}' GROUP BY m."TracksBatches"
                """));

            // Reducing the precision against a movement that needs it.
            var precision = await CreateMaterialAsync(first, $"PR-{round}", unit: "g", decimals: 3);
            var precisionUpdate = await UpdateBodyAsync(first, precision, decimals: 0);
            DisposeAll(await Task.WhenAll(
                SendRawAsync(first, StockIn(precision, 1.25m), Guid.NewGuid().ToString(), tokens[0]),
                SendRawAsync(second, HttpMethod.Put, $"/api/materials/{precision}", precisionUpdate, tokens[1])));

            Assert.True(await Database.ScalarAsync<bool>(
                $"""
                SELECT (m."QuantityDecimals" = 3 AND count(v."Id") = 1) OR (m."QuantityDecimals" = 0 AND count(v."Id") = 0)
                FROM inventory.materials m LEFT JOIN inventory.inventory_movements v ON v."MaterialId" = m."Id"
                WHERE m."Id" = '{precision}' GROUP BY m."QuantityDecimals"
                """));
        }
    }

    // ---- Database guarantees -------------------------------------------------------------------------------

    [Fact]
    public async Task TheDatabaseKeepsTheLedgerImmutableAndConsistentForAnyWriter()
    {
        var userId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var pieces = await CreateMaterialAsync(admin, "PC-01", decimals: 0);
        var tracked = await CreateMaterialAsync(admin, "ZR-01", tracksBatches: true);
        var lotA = await CreateBatchAsync(admin, tracked, "LOT-A", null);
        var lotB = await CreateBatchAsync(admin, tracked, "LOT-B", null);
        var other = await CreateMaterialAsync(admin, "ZR-02", tracksBatches: true);
        var otherLot = await CreateBatchAsync(admin, other, "LOT-C", null);
        var grams = await CreateMaterialAsync(admin, "GR-01", unit: "g", decimals: 3);
        await RecordOkAsync(admin, StockIn(pieces, 5m));
        await RecordOkAsync(admin, StockIn(tracked, 5m, batchId: lotA));
        await RecordOkAsync(admin, StockIn(grams, 1.25m));

        string Insert(string type, Guid materialId, Guid? batchId, string quantity, string? reason = null) =>
            $"""
            INSERT INTO inventory.inventory_movements ("Id", "Type", "MaterialId", "BatchId", "Quantity", "MovementDate", "OrderId", "Reason", "CreatedAt", "CreatedByUserId", "IdempotencyKey", "RequestFingerprint")
            VALUES (gen_random_uuid(), '{type}', '{materialId}', {(batchId is null ? "NULL" : $"'{batchId}'")}, {quantity}, current_date, NULL, {(reason is null ? "NULL" : $"'{reason}'")}, now(), '{userId}', gen_random_uuid(), repeat('a', 64))
            """;

        var refused = new (string Sql, string State, string? Constraint)[]
        {
            (Insert("StockOut", pieces, null, "-6"), PostgresErrorCodes.CheckViolation, "ck_inventory_movements_material_stock_not_negative"),
            (Insert("Adjustment", pieces, null, "-5.5", "x"), PostgresErrorCodes.CheckViolation, "ck_inventory_movements_quantity_scale"),
            (Insert("StockIn", pieces, null, "1.5"), PostgresErrorCodes.CheckViolation, "ck_inventory_movements_quantity_scale"),
            (Insert("StockOut", tracked, lotB, "-1"), PostgresErrorCodes.CheckViolation, "ck_inventory_movements_batch_stock_not_negative"),
            (Insert("StockIn", tracked, null, "1"), PostgresErrorCodes.CheckViolation, "ck_inventory_movements_batch_tracking"),
            (Insert("StockIn", pieces, lotA, "1"), PostgresErrorCodes.ForeignKeyViolation, null), // a batch of another material
            (Insert("StockIn", tracked, otherLot, "1"), PostgresErrorCodes.ForeignKeyViolation, null),
            (Insert("StockIn", pieces, null, "-1"), PostgresErrorCodes.CheckViolation, "ck_inventory_movements_quantity_sign"),
            (Insert("StockOut", pieces, null, "1"), PostgresErrorCodes.CheckViolation, "ck_inventory_movements_quantity_sign"),
            (Insert("Adjustment", pieces, null, "1"), PostgresErrorCodes.CheckViolation, "ck_inventory_movements_adjustment_reason"),
            (Insert("Transfer", pieces, null, "1"), PostgresErrorCodes.CheckViolation, null), // type (and therefore sign) check
            ("UPDATE inventory.inventory_movements SET \"Quantity\" = 100 WHERE \"Type\" = 'StockIn'", PostgresErrorCodes.RestrictViolation, null),
            ("UPDATE inventory.inventory_movements SET \"Reason\" = 'x'", PostgresErrorCodes.RestrictViolation, null),
            ("DELETE FROM inventory.inventory_movements", PostgresErrorCodes.RestrictViolation, null),
            ("TRUNCATE inventory.inventory_movements", PostgresErrorCodes.RestrictViolation, null),
            ($"UPDATE inventory.materials SET \"TracksBatches\" = true WHERE \"Id\" = '{pieces}'", PostgresErrorCodes.CheckViolation, "ck_materials_movement_history"),
            ($"UPDATE inventory.materials SET \"Unit\" = 'kg' WHERE \"Id\" = '{grams}'", PostgresErrorCodes.CheckViolation, "ck_materials_movement_history"),
            ($"UPDATE inventory.materials SET \"QuantityDecimals\" = 1 WHERE \"Id\" = '{grams}'", PostgresErrorCodes.CheckViolation, "ck_materials_movement_decimals"),
            ($"UPDATE inventory.material_batches SET \"MaterialId\" = '{other}' WHERE \"Id\" = '{lotA}'", PostgresErrorCodes.ForeignKeyViolation, null),
        };
        foreach (var (sql, state, constraint) in refused)
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(() => Database.ExecuteAsync(sql));
            Assert.Equal(state, exception.SqlState);
            if (constraint is not null)
            {
                Assert.Equal(constraint, exception.ConstraintName);
            }
        }

        // Consistent writes pass; compatible material changes pass.
        await Database.ExecuteAsync(Insert("StockOut", pieces, null, "-5"));
        await Database.ExecuteAsync(Insert("Adjustment", tracked, lotA, "-1", "Numërim"));
        await Database.ExecuteAsync($"UPDATE inventory.materials SET \"QuantityDecimals\" = 2, \"Name\" = 'Gips' WHERE \"Id\" = '{grams}'");
        Assert.Equal("1.250|0.000|4.000", await Database.ScalarAsync<string>(
            $"""
            SELECT string_agg(coalesce(s.total, 0)::text, '|' ORDER BY m."Code")
            FROM inventory.materials m LEFT JOIN (SELECT "MaterialId", sum("Quantity") AS total FROM inventory.inventory_movements GROUP BY "MaterialId") s ON s."MaterialId" = m."Id"
            WHERE m."Id" IN ('{pieces}', '{tracked}', '{grams}')
            """));
        Assert.Equal(4L, await Database.ScalarAsync<long>(
            "SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal AND tgname IN ('inventory_movements_guard', 'inventory_movements_reject_truncate', 'inventory_movements_check', 'materials_movement_guard')"));
    }

    // ---- Helpers ----------------------------------------------------------------------------------------

    private sealed record MovementBody(string Type, Guid MaterialId, Guid? BatchId, decimal Quantity, string? MovementDate, Guid? OrderId, string? Reason);

    private static MovementBody StockIn(Guid materialId, decimal quantity, Guid? batchId = null, string? reason = null) =>
        new("StockIn", materialId, batchId, quantity, null, null, reason);

    private static MovementBody StockOut(Guid materialId, decimal quantity, Guid? batchId = null, Guid? orderId = null, string? reason = null) =>
        new("StockOut", materialId, batchId, quantity, null, orderId, reason);

    private static MovementBody Adjustment(Guid materialId, decimal quantity, string? reason, Guid? batchId = null) =>
        new("Adjustment", materialId, batchId, quantity, null, null, reason);

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();

    private static uint Version(JsonElement element) => element.GetProperty("version").GetUInt32();

    private static string[] Codes(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("material").GetProperty("code").GetString()!)];

    private static async Task<HttpResponseMessage> SendKeyedAsync(HttpClient client, MovementBody body, Guid key) =>
        await SendRawAsync(client, body, key.ToString(), await AuthTestSupport.GetAntiforgeryTokenAsync(client));

    private static Task<HttpResponseMessage> SendRawAsync(HttpClient client, MovementBody body, string? idempotencyKey, string token) =>
        SendRawAsync(client, HttpMethod.Post, Movements, body, token, idempotencyKey);

    private static async Task<HttpResponseMessage> SendRawAsync(HttpClient client, HttpMethod method, string path, object body, string token, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, body.GetType()) };
        request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> RecordOkAsync(HttpClient client, MovementBody body, Guid? key = null)
    {
        using var response = await SendKeyedAsync(client, body, key ?? Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonAsync(response);
    }

    private static void DisposeAll(IEnumerable<HttpResponseMessage> responses)
    {
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    private static async Task<Guid> CreateMaterialAsync(HttpClient client, string code, string? name = null, string unit = "copë", int decimals = 0, decimal? minimum = null, bool tracksBatches = false)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/materials", new
        {
            code, name = name ?? "Material " + code, unit, quantityDecimals = decimals, minimumQuantity = minimum, categoryId = (Guid?)null, supplierId = (Guid?)null, tracksBatches,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Id(await JsonAsync(response));
    }

    /// <summary>The PUT /api/materials/{id} body with the material's current values, changed as given.</summary>
    private static async Task<Dictionary<string, object?>> UpdateBodyAsync(
        HttpClient client, Guid id, string? unit = null, int? decimals = null, bool? tracksBatches = null, bool? isActive = null, string? name = null)
    {
        var current = await GetJsonAsync(client, $"/api/materials/{id}");
        var minimum = current.GetProperty("minimumQuantity");
        return new Dictionary<string, object?>
        {
            ["code"] = current.GetProperty("code").GetString(),
            ["name"] = name ?? current.GetProperty("name").GetString(),
            ["unit"] = unit ?? current.GetProperty("unit").GetString(),
            ["quantityDecimals"] = decimals ?? current.GetProperty("quantityDecimals").GetInt32(),
            ["minimumQuantity"] = minimum.ValueKind == JsonValueKind.Null ? null : minimum.GetDecimal(),
            ["categoryId"] = null,
            ["supplierId"] = null,
            ["tracksBatches"] = tracksBatches ?? current.GetProperty("tracksBatches").GetBoolean(),
            ["isActive"] = isActive ?? current.GetProperty("isActive").GetBoolean(),
            ["version"] = Version(current),
        };
    }

    private static async Task<HttpResponseMessage> SendUpdateAsync(
        HttpClient client, Guid id, string? unit = null, int? decimals = null, bool? tracksBatches = null, bool? isActive = null, string? name = null) =>
        await SendAsync(client, HttpMethod.Put, $"/api/materials/{id}", await UpdateBodyAsync(client, id, unit, decimals, tracksBatches, isActive, name));

    private static async Task UpdateMaterialAsync(
        HttpClient client, Guid id, string? unit = null, int? decimals = null, bool? tracksBatches = null, bool? isActive = null, string? name = null)
    {
        using var response = await SendUpdateAsync(client, id, unit, decimals, tracksBatches, isActive, name);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task SetCostAsync(HttpClient client, Guid id, decimal amount)
    {
        var version = Version(await GetJsonAsync(client, $"/api/materials/{id}"));
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/materials/{id}/cost", new { amount, currency = "EUR", version });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> CreateBatchAsync(HttpClient client, Guid materialId, string lotNumber, DateOnly? expiryDate)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/materials/{materialId}/batches", new { lotNumber, expiryDate });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Id(await JsonAsync(response));
    }

    private static async Task UpdateBatchAsync(HttpClient client, Guid materialId, Guid batchId, bool isActive)
    {
        var current = await GetJsonAsync(client, $"/api/materials/{materialId}/batches/{batchId}");
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/materials/{materialId}/batches/{batchId}", new
        {
            lotNumber = current.GetProperty("lotNumber").GetString(),
            expiryDate = current.GetProperty("expiryDate").ValueKind == JsonValueKind.Null ? null : current.GetProperty("expiryDate").GetString(),
            isActive,
            version = Version(current),
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>A pending order (customer, product with a standard ALL price) created through the API.</summary>
    private static async Task<JsonElement> CreateOrderAsync(HttpClient client)
    {
        Guid customerId, productId;
        using (var customer = await SendAsync(client, HttpMethod.Post, "/api/customers", new { name = "Klinika Alfa", defaultCurrency = "ALL" }))
        {
            Assert.Equal(HttpStatusCode.Created, customer.StatusCode);
            customerId = Id(await JsonAsync(customer));
        }

        using (var product = await SendAsync(client, HttpMethod.Post, "/api/products", new { code = "KR-01", name = "Kurorë", unit = "copë" }))
        {
            Assert.Equal(HttpStatusCode.Created, product.StatusCode);
            productId = Id(await JsonAsync(product));
        }

        var productVersion = Version(await GetJsonAsync(client, $"/api/products/{productId}"));
        using (var prices = await SendAsync(client, HttpMethod.Put, $"/api/products/{productId}/prices", new { all = 5000m, eur = (decimal?)null, version = productVersion }))
        {
            Assert.Equal(HttpStatusCode.OK, prices.StatusCode);
        }

        var body = new { customerId, currency = "ALL", items = new[] { new { productId, quantity = 1 } } };
        using var order = await SendRawAsync(client, HttpMethod.Post, "/api/orders", body, await AuthTestSupport.GetAntiforgeryTokenAsync(client), Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, order.StatusCode);
        return await JsonAsync(order);
    }
}
