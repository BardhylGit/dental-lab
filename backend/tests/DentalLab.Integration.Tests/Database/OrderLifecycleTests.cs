using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Domain.Common;
using DentalLab.Domain.Orders;
using DentalLab.Integration.Tests.Api;
using Npgsql;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// The order lifecycle (T16, D005) against real PostgreSQL: the transition matrix through the API,
/// reopen and cancel with permissions and reasons, edit restrictions per status, optimistic concurrency
/// (also under forced row-lock races), transactional audit, number and snapshot preservation, amount
/// hiding and patient-reference privacy.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class OrderLifecycleTests(PostgresServerFixture server) : IdentityApiTestBase(server)
{
    private const string PatientMarker = "PAC-LC-5521";

    /// <summary>The lifecycle audit actions (status changes, cancel, reopen).</summary>
    private const string LifecycleActions = "('order.status_changed', 'order.cancelled', 'order.reopened')";

    private const string P = OrderStatuses.Pending;
    private const string IP = OrderStatuses.InProgress;
    private const string R = OrderStatuses.Ready;
    private const string D = OrderStatuses.Delivered;
    private const string C = OrderStatuses.Cancelled;

    /// <summary>A cancel losing to a reopen sees either the Delivered order (not cancellable) or the new version.</summary>
    private static readonly string[] CancelRaceCodes = ["order_transition_not_allowed", "concurrency_conflict"];

    private static int Year => BusinessCalendar.Today(TimeProvider.System).Year;

    // ---- The matrix ---------------------------------------------------------------------------------------

    /// <summary>The allowed operations per status (D005) with the resulting status; everything else is 409.</summary>
    private static readonly Dictionary<(string From, string Operation), string> AllowedThroughApi = new()
    {
        [(P, "status:" + IP)] = IP,
        [(P, "cancel")] = C,
        [(IP, "status:" + R)] = R,
        [(IP, "cancel")] = C,
        [(R, "status:" + IP)] = IP,
        [(R, "status:" + D)] = D,
        [(R, "cancel")] = C,
        [(D, "reopen")] = R,
    };

    [Fact]
    public async Task TheApiFollowsTheTransitionMatrix()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        string[] operations = [.. OrderStatuses.All.Select(status => "status:" + status), "cancel", "reopen"];
        var checkedAllowed = 0;

        foreach (var from in OrderStatuses.All)
        {
            foreach (var operation in operations)
            {
                var order = await OrderInAsync(admin, setup, from);
                var auditBefore = await AuditCountAsync(order.Id);

                using var response = await OperateAsync(admin, order.Id, operation, order.Version);

                if (AllowedThroughApi.TryGetValue((from, operation), out var expected))
                {
                    Assert.True(response.StatusCode == HttpStatusCode.OK, $"{from} {operation}: {response.StatusCode}");
                    var body = await JsonAsync(response);
                    Assert.Equal(expected, body.GetProperty("status").GetString());
                    Assert.Equal(order.Number, body.GetProperty("number").GetString());
                    Assert.NotEqual(order.Version, body.GetProperty("version").GetUInt32());
                    Assert.Equal(auditBefore + 1, await AuditCountAsync(order.Id));
                    checkedAllowed++;
                }
                else
                {
                    await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "order_transition_not_allowed");
                    var current = await GetJsonAsync(admin, $"/api/orders/{order.Id}");
                    Assert.Equal(from, current.GetProperty("status").GetString());
                    Assert.Equal(order.Version, current.GetProperty("version").GetUInt32());
                    Assert.Equal(auditBefore, await AuditCountAsync(order.Id));
                }
            }
        }

        Assert.Equal(AllowedThroughApi.Count, checkedAllowed);
    }

    // ---- Permissions and amount hiding -------------------------------------------------------------------

    [Fact]
    public async Task EachLifecycleOperationNeedsItsOwnPermissionButNotPricesView()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var pending = await OrderInAsync(admin, setup, P);
        var delivered = await OrderInAsync(admin, setup, D);
        var lifecyclePermissions = new[] { Permissions.OrdersUpdateStatus, Permissions.OrdersCancel, Permissions.OrdersReopen };

        // Every other permission (Prices.View and administration included) grants no lifecycle operation.
        await CreateUserAsync("almost", await CreateRoleAsync("Pothuajse administrator", [.. Permissions.All.Except(lifecyclePermissions)]));
        await CreateUserAsync("mover", await CreateRoleAsync("Teknik", Permissions.OrdersUpdateStatus));
        await CreateUserAsync("canceller", await CreateRoleAsync("Anulues", Permissions.OrdersCancel));
        await CreateUserAsync("reopener", await CreateRoleAsync("Rihapës", Permissions.OrdersReopen));
        var almost = await SignInAsync("almost");
        var mover = await SignInAsync("mover");
        var canceller = await SignInAsync("canceller");
        var reopener = await SignInAsync("reopener");

        using (var anonymous = await OperateAsync(NewClient(), pending.Id, "status:" + IP, pending.Version))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        var forbidden = new (HttpClient Client, Placed Order, string Operation)[]
        {
            (almost, pending, "status:" + IP), (almost, pending, "cancel"), (almost, delivered, "reopen"),
            (mover, pending, "cancel"), (mover, delivered, "reopen"),
            (canceller, pending, "status:" + IP), (canceller, delivered, "reopen"),
            (reopener, pending, "status:" + IP), (reopener, pending, "cancel"),
        };
        foreach (var (client, order, operation) in forbidden)
        {
            using var response = await OperateAsync(client, order.Id, operation, order.Version);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" IN {LifecycleActions} AND \"ActorUserName\" <> 'admin'"));
        Assert.Equal(P, (await GetJsonAsync(admin, $"/api/orders/{pending.Id}")).GetProperty("status").GetString());

        // Each permission alone suffices, and its response carries no amounts.
        var allowed = new (HttpClient Client, Placed Order, string Operation, string Expected)[]
        {
            (mover, pending, "status:" + IP, IP),
            (reopener, delivered, "reopen", R),
        };
        var version = 0u;
        foreach (var (client, order, operation, expected) in allowed)
        {
            using var response = await OperateAsync(client, order.Id, operation, order.Version);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            AssertHasNoAmounts(text);
            var body = JsonDocument.Parse(text).RootElement;
            Assert.Equal(expected, body.GetProperty("status").GetString());
            Assert.Equal(2, body.GetProperty("items")[0].GetProperty("quantity").GetInt32());
            if (order == pending)
            {
                version = body.GetProperty("version").GetUInt32();
            }
        }

        using (var cancel = await OperateAsync(canceller, pending.Id, "cancel", version))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            var text = await cancel.Content.ReadAsStringAsync();
            AssertHasNoAmounts(text);
            Assert.Equal(C, JsonDocument.Parse(text).RootElement.GetProperty("status").GetString());
        }

        // With Prices.View the same operation responds with amounts.
        var withPrices = await OrderInAsync(admin, setup, P);
        using (var response = await OperateAsync(admin, withPrices.Id, "status:" + IP, withPrices.Version))
        {
            var body = await JsonAsync(response);
            Assert.Equal("79034", body.GetProperty("total").GetRawText());
        }
    }

    // ---- Reasons and validation --------------------------------------------------------------------------

    [Fact]
    public async Task CancelAndReopenNeedANonBlankReason()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var pending = await OrderInAsync(admin, setup, P);
        var delivered = await OrderInAsync(admin, setup, D);
        var lifecycleBefore = await LifecycleAuditCountAsync();

        var invalid = new (Placed Order, string Operation, object Body, string Field)[]
        {
            (pending, "cancel", new { reason = "", version = pending.Version }, "reason"),
            (pending, "cancel", new { reason = "   ", version = pending.Version }, "reason"),
            (pending, "cancel", new { version = pending.Version }, "reason"),
            (pending, "cancel", new { reason = new string('x', 501), version = pending.Version }, "reason"),
            (delivered, "reopen", new { reason = "", version = delivered.Version }, "reason"),
            (delivered, "reopen", new { reason = " \t ", version = delivered.Version }, "reason"),
            (delivered, "reopen", new { version = delivered.Version }, "reason"),
            (pending, "status", new { status = "Archived", version = pending.Version }, "status"),
            (pending, "status", new { status = "inprogress", version = pending.Version }, "status"),
            (pending, "status", new { version = pending.Version }, "status"),
        };
        foreach (var (order, operation, body, field) in invalid)
        {
            using var response = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{order.Id}/{operation}", body);
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
            Assert.True(HasError(problem, field), $"{operation}: {problem}");
        }

        Assert.Equal(lifecycleBefore, await LifecycleAuditCountAsync());
        Assert.Equal(P, await StatusAsync(pending.Id));
        Assert.Equal(D, await StatusAsync(delivered.Id));
    }

    // ---- Reopen ------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReopenKeepsTheNumberAndSnapshotsAndIsAuditedWithItsReason()
    {
        var adminId = await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var created = await CreateOrderAsync(admin, setup, PatientMarker, Line(setup.CrownId, 2), Line(setup.ModelId, 1, 5000m));
        var order = await DriveAsync(admin, created, D);
        var before = await GetJsonAsync(admin, $"/api/orders/{order.Id}");

        // Catalog prices change after delivery; reopening must not reprice anything.
        await SetStandardPricesAsync(admin, setup.CrownId, 41000m);
        await SetStandardPricesAsync(admin, setup.ModelId, 5555m);

        using var reopen = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{order.Id}/reopen", new { reason = "  Riparim i ngjyrës  ", version = order.Version });
        Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        var reopened = await JsonAsync(reopen);
        Assert.Equal(R, reopened.GetProperty("status").GetString());
        Assert.Equal(created.Number, reopened.GetProperty("number").GetString());
        Assert.Equal($"ORD-{Year}-00001", reopened.GetProperty("number").GetString());
        Assert.Equal(before.GetProperty("items").GetRawText(), reopened.GetProperty("items").GetRawText());
        Assert.Equal(before.GetProperty("total").GetRawText(), reopened.GetProperty("total").GetRawText());
        Assert.Equal(PatientMarker, reopened.GetProperty("patientReference").GetString());

        // The audit trail is the history: creation, three status changes and the reopen, in order.
        Assert.Equal(
            "order.created,order.status_changed,order.status_changed,order.status_changed,order.reopened",
            await Database.ScalarAsync<string>($"SELECT string_agg(\"Action\", ',' ORDER BY \"Id\") FROM audit.entries WHERE \"EntityId\" = '{order.Id}'"));
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "Changes"->'status'->>'from' = 'Delivered' AND "Changes"->'status'->>'to' = 'Ready'
                AND "Changes"->>'reason' = 'Riparim i ngjyrës' AND "Changes"->>'number' = '{created.Number}'
                AND "ActorUserId" = '{adminId}' AND "EntityType" = 'order' AND "OccurredAt" IS NOT NULL
            FROM audit.entries WHERE "Action" = 'order.reopened'
            """));
        Assert.Equal(
            "Pending>InProgress,InProgress>Ready,Ready>Delivered",
            await Database.ScalarAsync<string>(
                $"SELECT string_agg(\"Changes\"->'status'->>'from' || '>' || (\"Changes\"->'status'->>'to'), ',' ORDER BY \"Id\") FROM audit.entries WHERE \"Action\" = 'order.status_changed' AND \"EntityId\" = '{order.Id}'"));

        // Ready again: lines may be edited, existing lines keep their snapshots.
        var items = reopened.GetProperty("items");
        var lines = items.EnumerateArray()
            .Select(item => (object)new { id = item.GetProperty("id").GetGuid(), productId = item.GetProperty("productId").GetGuid(), quantity = item.GetProperty("quantity").GetInt32() + 1 })
            .ToArray();
        using (var edit = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{order.Id}/items", new { items = lines, version = reopened.GetProperty("version").GetUInt32() }))
        {
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
            var edited = await JsonAsync(edit);
            Assert.Equal("39517", edited.GetProperty("items")[0].GetProperty("prices").GetProperty("unitPrice").GetRawText());
            Assert.Equal("5000", edited.GetProperty("items")[1].GetProperty("prices").GetProperty("unitPrice").GetRawText());
            Assert.Equal("128551", edited.GetProperty("total").GetRawText());
        }

        // An auditor without Prices.View sees the lifecycle events in full; none carries an amount or the patient reference.
        await CreateUserAsync("auditor", await CreateRoleAsync("Auditues", Permissions.AuditView));
        var auditor = await SignInAsync("auditor");
        using (var response = await GetAsync(auditor, "/api/audit?action=order.reopened"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var entry = (await JsonAsync(response)).GetProperty("items")[0];
            var changes = JsonDocument.Parse(entry.GetProperty("changes").GetString()!).RootElement;
            Assert.Equal("Riparim i ngjyrës", changes.GetProperty("reason").GetString());
            Assert.Equal("Delivered", changes.GetProperty("status").GetProperty("from").GetString());
        }

        Assert.Equal(0L, await Database.ScalarAsync<long>(
            $"SELECT count(*) FROM audit.entries WHERE \"Action\" IN {LifecycleActions} AND (\"Changes\"::text LIKE '%{PatientMarker}%' OR \"Changes\"::text LIKE '%39517%' OR \"Changes\" ? 'total')"));
        AssertLogsNeverContain(PatientMarker);
    }

    // ---- Cancel ------------------------------------------------------------------------------------------

    [Fact]
    public async Task CancelKeepsTheOrderAndItsNumberAndBlocksEveryFurtherChange()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView));
        var first = await CreateOrderAsync(admin, setup, PatientMarker, Line(setup.CrownId, 2));
        await CreateOrderAsync(admin, setup, null, Line(setup.CrownId, 1));
        var inProgress = await DriveAsync(admin, first, IP);

        using var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{first.Id}/cancel", new { reason = "Klienti e anuloi", version = inProgress.Version });
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var cancelled = await JsonAsync(cancel);
        var version = cancelled.GetProperty("version").GetUInt32();
        var lineId = cancelled.GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.Equal(C, cancelled.GetProperty("status").GetString());
        Assert.Equal(first.Number, cancelled.GetProperty("number").GetString());
        Assert.Equal("79034", cancelled.GetProperty("total").GetRawText());
        Assert.True(await Database.ScalarAsync<bool>(
            $"""
            SELECT "Changes"->'status'->>'from' = 'InProgress' AND "Changes"->'status'->>'to' = 'Cancelled' AND "Changes"->>'reason' = 'Klienti e anuloi'
            FROM audit.entries WHERE "Action" = 'order.cancelled' AND "EntityId" = '{first.Id}'
            """));
        var auditAfterCancel = await AuditCountAsync(first.Id);

        // Cancelled is terminal: no edit, transition, second cancel or reopen.
        var rejected = new (HttpMethod Method, string Path, object Body, string Code)[]
        {
            (HttpMethod.Put, $"/api/orders/{first.Id}", new { receivedDate = "2026-12-01", notes = "x", version }, "order_not_editable"),
            (HttpMethod.Put, $"/api/orders/{first.Id}/items", new { items = new[] { new { id = lineId, productId = setup.CrownId, quantity = 5 } }, version }, "order_not_editable"),
            (HttpMethod.Put, $"/api/orders/{first.Id}/assignments", new { assigneeIds = new[] { technician }, version }, "order_not_editable"),
            (HttpMethod.Post, $"/api/orders/{first.Id}/status", new { status = IP, version }, "order_transition_not_allowed"),
            (HttpMethod.Post, $"/api/orders/{first.Id}/status", new { status = P, version }, "order_transition_not_allowed"),
            (HttpMethod.Post, $"/api/orders/{first.Id}/cancel", new { reason = "Përsëri", version }, "order_transition_not_allowed"),
            (HttpMethod.Post, $"/api/orders/{first.Id}/reopen", new { reason = "Gabim", version }, "order_transition_not_allowed"),
        };
        foreach (var (method, path, body, code) in rejected)
        {
            using var response = await SendAsync(admin, method, path, body);
            var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, code);
            Assert.DoesNotContain(PatientMarker, problem.GetRawText(), StringComparison.Ordinal);
        }

        var after = await GetJsonAsync(admin, $"/api/orders/{first.Id}");
        Assert.Equal(C, after.GetProperty("status").GetString());
        Assert.Equal(version, after.GetProperty("version").GetUInt32());
        Assert.Equal(cancelled.GetProperty("items").GetRawText(), after.GetProperty("items").GetRawText());
        Assert.Equal(0, after.GetProperty("assignees").GetArrayLength());
        Assert.Equal(auditAfterCancel, await AuditCountAsync(first.Id));

        // The order and its number stay; numbering continues without reuse.
        var third = await CreateOrderAsync(admin, setup, null, Line(setup.CrownId, 1));
        Assert.Equal($"ORD-{Year}-00003", third.Number);
        Assert.Equal(3L, await Database.ScalarAsync<long>("SELECT count(*) FROM orders.orders"));
        Assert.Equal(1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM orders.orders WHERE \"Number\" = '{first.Number}' AND \"Status\" = 'Cancelled'"));
        Assert.Equal(3L, await Database.ScalarAsync<long>("SELECT \"LastNumber\" FROM documents.document_sequences"));
    }

    // ---- Edit restrictions -------------------------------------------------------------------------------

    [Theory]
    [InlineData(P, true, true)]
    [InlineData(IP, true, true)]
    [InlineData(R, true, true)]
    [InlineData(D, false, true)]
    [InlineData(C, false, false)]
    public async Task EditsArePermittedPerStatus(string status, bool linesEditable, bool detailsEditable)
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView));
        var order = await OrderInAsync(admin, setup, status);
        var current = await GetJsonAsync(admin, $"/api/orders/{order.Id}");
        var lineId = current.GetProperty("items")[0].GetProperty("id").GetGuid();
        var version = order.Version;

        var edits = new (string Action, HttpMethod Method, string Path, Func<uint, object> Body, bool Allowed)[]
        {
            ("order.items_updated", HttpMethod.Put, $"/api/orders/{order.Id}/items",
                v => new { items = new object[] { new { id = lineId, productId = setup.CrownId, quantity = 3 }, Line(setup.ModelId, 1) }, version = v }, linesEditable),
            ("order.updated", HttpMethod.Put, $"/api/orders/{order.Id}",
                v => new { receivedDate = "2026-12-01", notes = "Shënim i ri", version = v }, detailsEditable),
            ("order.assignments_updated", HttpMethod.Put, $"/api/orders/{order.Id}/assignments",
                v => new { assigneeIds = new[] { technician }, version = v }, detailsEditable),
        };
        foreach (var (action, method, path, body, allowed) in edits)
        {
            using var response = await SendAsync(admin, method, path, body(version));
            if (allowed)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var edited = await JsonAsync(response);
                Assert.Equal(status, edited.GetProperty("status").GetString());
                version = edited.GetProperty("version").GetUInt32();
            }
            else
            {
                await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "order_not_editable");
            }

            Assert.Equal(allowed ? 1L : 0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = '{action}' AND \"EntityId\" = '{order.Id}'"));
        }

        var final = await GetJsonAsync(admin, $"/api/orders/{order.Id}");
        Assert.Equal(status, final.GetProperty("status").GetString());
        Assert.Equal(linesEditable ? 2 : 1, final.GetProperty("items").GetArrayLength());
        Assert.Equal(linesEditable ? "122872" : "79034", final.GetProperty("total").GetRawText());
    }

    // ---- Concurrency -------------------------------------------------------------------------------------

    [Fact]
    public async Task StaleVersionsAreConflictsAndChangeNothing()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var created = await CreateOrderAsync(admin, setup, null, Line(setup.CrownId, 2));
        var started = await DriveAsync(admin, created, IP);
        var delivered = await OrderInAsync(admin, setup, D);
        var lifecycleBefore = await LifecycleAuditCountAsync();

        var stale = new (Guid Id, string Operation, uint Version)[]
        {
            (created.Id, "status:" + R, created.Version), // allowed from InProgress, but based on the Pending version
            (created.Id, "cancel", created.Version),
            (created.Id, "status:" + R, started.Version + 1),
            (delivered.Id, "reopen", delivered.Version - 1),
        };
        foreach (var (id, operation, version) in stale)
        {
            using var response = await OperateAsync(admin, id, operation, version);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "concurrency_conflict");
        }

        Assert.Equal(lifecycleBefore, await LifecycleAuditCountAsync());
        Assert.Equal(IP, await StatusAsync(created.Id));
        Assert.Equal(D, await StatusAsync(delivered.Id));
    }

    [Fact]
    public async Task OfTwoTransitionsFromTheSameVersionOnlyOneCommits()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);

        // Deliver vs cancel of a Ready order, both past their checks before either writes.
        var ready = await OrderInAsync(admin, setup, R);
        var before = await LifecycleAuditCountAsync();
        var responses = await RaceAsync(
            ready.Id,
            () => OperateAsync(admin, ready.Id, "status:" + D, ready.Version),
            () => OperateAsync(second, ready.Id, "cancel", ready.Version));
        var winner = await SingleWinnerAsync(responses);
        Assert.Equal(winner == 0 ? D : C, await StatusAsync(ready.Id));
        Assert.Equal(before + 1, await LifecycleAuditCountAsync());

        // The same transition twice (a double click from two sessions).
        var pending = await OrderInAsync(admin, setup, P);
        before = await LifecycleAuditCountAsync();
        responses = await RaceAsync(
            pending.Id,
            () => OperateAsync(admin, pending.Id, "status:" + IP, pending.Version),
            () => OperateAsync(second, pending.Id, "status:" + IP, pending.Version));
        await SingleWinnerAsync(responses);
        Assert.Equal(IP, await StatusAsync(pending.Id));
        Assert.Equal(before + 1, await LifecycleAuditCountAsync());
    }

    [Fact]
    public async Task ALineEditCannotRacePastDelivery()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var ready = await OrderInAsync(admin, setup, R);
            var lineId = (await GetJsonAsync(admin, $"/api/orders/{ready.Id}")).GetProperty("items")[0].GetProperty("id").GetGuid();
            var edit = new { items = new[] { new { id = lineId, productId = setup.CrownId, quantity = 5 } }, version = ready.Version };
            Func<Task<HttpResponseMessage>> deliver = () => OperateAsync(second, ready.Id, "status:" + D, ready.Version);
            Func<Task<HttpResponseMessage>> editLines = () => SendAsync(admin, HttpMethod.Put, $"/api/orders/{ready.Id}/items", edit);

            // Both orders of arrival: the guard read and the write use the same version, so whichever commits second fails.
            var responses = attempt == 0 ? await RaceAsync(ready.Id, deliver, editLines) : await RaceAsync(ready.Id, editLines, deliver);
            var winner = await SingleWinnerAsync(responses);
            var deliveryWon = (attempt == 0 ? winner == 0 : winner == 1);

            var status = await StatusAsync(ready.Id);
            var quantity = await Database.ScalarAsync<int>($"SELECT \"Quantity\" FROM orders.order_items WHERE \"Id\" = '{lineId}'");
            var total = await Database.ScalarAsync<decimal>($"SELECT \"Total\" FROM orders.orders WHERE \"Id\" = '{ready.Id}'");
            Assert.Equal(deliveryWon ? (D, 2, 79034m) : (R, 5, 197585m), (status, quantity, total));
            Assert.Equal(deliveryWon ? 0L : 1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.items_updated' AND \"EntityId\" = '{ready.Id}'"));

            // A delivered order's lines stay closed.
            if (deliveryWon)
            {
                var delivered = await GetJsonAsync(admin, $"/api/orders/{ready.Id}");
                using var late = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{ready.Id}/items", edit with { version = delivered.GetProperty("version").GetUInt32() });
                await ProblemDetailsAssert.IsProblemAsync(late, HttpStatusCode.Conflict, "order_not_editable");
            }
        }
    }

    [Fact]
    public async Task ReopenAndCancelCannotRaceIntoAnInvalidState()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var delivered = await OrderInAsync(admin, setup, D);

        var responses = await Task.WhenAll(
            SendAsync(admin, HttpMethod.Post, $"/api/orders/{delivered.Id}/reopen", new { reason = "Riparim", version = delivered.Version }),
            SendAsync(second, HttpMethod.Post, $"/api/orders/{delivered.Id}/cancel", new { reason = "Anulim", version = delivered.Version }));
        try
        {
            Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, responses[1].StatusCode);
            var code = JsonDocument.Parse(await responses[1].Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString();
            Assert.Contains(code, CancelRaceCodes);
        }
        finally
        {
            DisposeAll(responses);
        }

        Assert.Equal(R, await StatusAsync(delivered.Id));
        Assert.Equal(0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.cancelled' AND \"EntityId\" = '{delivered.Id}'"));

        // Cancelling a Ready order and reworking it, both based on the same version: one wins, never both.
        var ready = (await GetJsonAsync(admin, $"/api/orders/{delivered.Id}")).GetProperty("version").GetUInt32();
        var raced = await RaceAsync(
            delivered.Id,
            () => SendAsync(admin, HttpMethod.Post, $"/api/orders/{delivered.Id}/cancel", new { reason = "Anulim", version = ready }),
            () => OperateAsync(second, delivered.Id, "status:" + IP, ready));
        var winner = await SingleWinnerAsync(raced);
        Assert.Equal(winner == 0 ? C : IP, await StatusAsync(delivered.Id));
    }

    [Fact]
    public async Task TransitionsAndOtherEditsShareTheOrderVersion()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var second = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView));

        var first = await OrderInAsync(admin, setup, P);
        var responses = await RaceAsync(
            first.Id,
            () => OperateAsync(admin, first.Id, "status:" + IP, first.Version),
            () => SendAsync(second, HttpMethod.Put, $"/api/orders/{first.Id}/assignments", new { assigneeIds = new[] { technician }, version = first.Version }));
        var winner = await SingleWinnerAsync(responses);
        Assert.Equal(winner == 0 ? IP : P, await StatusAsync(first.Id));
        Assert.Equal(winner == 0 ? 0L : 1L, await Database.ScalarAsync<long>($"SELECT count(*) FROM orders.order_assignments WHERE \"OrderId\" = '{first.Id}'"));

        var other = await OrderInAsync(admin, setup, R);
        responses = await RaceAsync(
            other.Id,
            () => SendAsync(admin, HttpMethod.Put, $"/api/orders/{other.Id}", new { receivedDate = "2026-11-30", notes = "Ndryshuar", version = other.Version }),
            () => OperateAsync(second, other.Id, "status:" + D, other.Version));
        winner = await SingleWinnerAsync(responses);
        Assert.Equal(winner == 0 ? R : D, await StatusAsync(other.Id));
        Assert.Equal(winner == 0 ? 1L : 0L, await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" = 'order.updated' AND \"EntityId\" = '{other.Id}'"));
    }

    // ---- Helpers -----------------------------------------------------------------------------------------

    private sealed record Setup(Guid CustomerId, Guid CrownId, Guid ModelId);

    /// <summary>An order as the caller last saw it.</summary>
    private sealed record Placed(Guid Id, string Number, uint Version);

    /// <summary>A customer and two products: crown ALL 39517, model ALL 4321.</summary>
    private static async Task<Setup> SetUpAsync(HttpClient admin)
    {
        using var customer = await SendAsync(admin, HttpMethod.Post, "/api/customers", new { name = "Klinika Beta", defaultCurrency = "ALL" });
        Assert.Equal(HttpStatusCode.Created, customer.StatusCode);
        var crown = await CreateProductAsync(admin, "KZ-11");
        var model = await CreateProductAsync(admin, "MD-11");
        await SetStandardPricesAsync(admin, crown, 39517m);
        await SetStandardPricesAsync(admin, model, 4321m);
        return new Setup((await JsonAsync(customer)).GetProperty("id").GetGuid(), crown, model);
    }

    private static async Task<Guid> CreateProductAsync(HttpClient client, string code)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/products", new { code, name = "Produkt " + code, unit = "copë" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task SetStandardPricesAsync(HttpClient client, Guid productId, decimal all)
    {
        var version = (await GetJsonAsync(client, $"/api/products/{productId}")).GetProperty("version").GetUInt32();
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/products/{productId}/prices", new { all, eur = (decimal?)null, version });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static object Line(Guid productId, int quantity, decimal? unitPrice = null) => new { productId, quantity, unitPrice };

    /// <summary>Creates a Pending ALL order (default: two crowns, total 79034).</summary>
    private static async Task<Placed> CreateOrderAsync(HttpClient client, Setup setup, string? patientReference, params object[] items)
    {
        var token = await AuthTestSupport.GetAntiforgeryTokenAsync(client);
        var body = new { customerId = setup.CustomerId, currency = "ALL", patientReference, items };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders") { Content = JsonContent.Create(body) };
        request.Headers.Add(AntiforgeryConfiguration.HeaderName, token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await JsonAsync(response);
        Assert.Equal(P, order.GetProperty("status").GetString());
        return new Placed(order.GetProperty("id").GetGuid(), order.GetProperty("number").GetString()!, order.GetProperty("version").GetUInt32());
    }

    /// <summary>A new two-crown order brought to <paramref name="status"/> through the API.</summary>
    private static async Task<Placed> OrderInAsync(HttpClient admin, Setup setup, string status) =>
        await DriveAsync(admin, await CreateOrderAsync(admin, setup, null, Line(setup.CrownId, 2)), status);

    /// <summary>Moves an order forward from Pending along the shortest allowed path.</summary>
    private static async Task<Placed> DriveAsync(HttpClient admin, Placed order, string status)
    {
        string[] steps = status switch
        {
            P => [],
            IP => ["status:" + IP],
            R => ["status:" + IP, "status:" + R],
            D => ["status:" + IP, "status:" + R, "status:" + D],
            C => ["cancel"],
            _ => throw new ArgumentOutOfRangeException(nameof(status)),
        };
        var current = order;
        foreach (var step in steps)
        {
            using var response = await OperateAsync(admin, current.Id, step, current.Version);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            current = current with { Version = (await JsonAsync(response)).GetProperty("version").GetUInt32() };
        }

        return current;
    }

    /// <summary><c>status:X</c>, <c>cancel</c> or <c>reopen</c> with a valid reason.</summary>
    private static Task<HttpResponseMessage> OperateAsync(HttpClient client, Guid id, string operation, uint version) => operation switch
    {
        "cancel" => SendAsync(client, HttpMethod.Post, $"/api/orders/{id}/cancel", new { reason = "Arsye anulimi", version }),
        "reopen" => SendAsync(client, HttpMethod.Post, $"/api/orders/{id}/reopen", new { reason = "Arsye rihapjeje", version }),
        _ when operation.StartsWith("status:", StringComparison.Ordinal) =>
            SendAsync(client, HttpMethod.Post, $"/api/orders/{id}/status", new { status = operation["status:".Length..], version }),
        _ => throw new ArgumentOutOfRangeException(nameof(operation)),
    };

    /// <summary>
    /// Holds the order row locked while the requests run, so each one passes its checks and then waits
    /// to write; releasing the lock lets them commit one after another against the same version.
    /// </summary>
    private async Task<HttpResponseMessage[]> RaceAsync(Guid orderId, params Func<Task<HttpResponseMessage>>[] requests)
    {
        await using var connection = new NpgsqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        Task<HttpResponseMessage[]> all;
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await using (var command = new NpgsqlCommand($"SELECT 1 FROM orders.orders WHERE \"Id\" = '{orderId}' FOR UPDATE", connection, transaction))
            {
                await command.ExecuteScalarAsync();
            }

            all = Task.WhenAll(requests.Select(request => request()));
            await WaitForLockWaitsAsync(requests.Length);
            await transaction.RollbackAsync();
        }

        return await all;
    }

    /// <summary>Exactly one request succeeded and the other is 409 <c>concurrency_conflict</c>; returns the winner's index.</summary>
    private static async Task<int> SingleWinnerAsync(HttpResponseMessage[] responses)
    {
        try
        {
            var winner = Assert.Single(Enumerable.Range(0, responses.Length), index => responses[index].StatusCode == HttpStatusCode.OK);
            foreach (var loser in responses.Where((_, index) => index != winner))
            {
                await ProblemDetailsAssert.IsProblemAsync(loser, HttpStatusCode.Conflict, "concurrency_conflict");
            }

            return winner;
        }
        finally
        {
            DisposeAll(responses);
        }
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

        Assert.Fail("The requests never waited for the order row.");
    }

    private async Task<string> StatusAsync(Guid id) =>
        await Database.ScalarAsync<string>($"SELECT \"Status\" FROM orders.orders WHERE \"Id\" = '{id}'") ?? string.Empty;

    private async Task<long> AuditCountAsync(Guid id) =>
        await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"EntityId\" = '{id}'");

    private async Task<long> LifecycleAuditCountAsync() =>
        await Database.ScalarAsync<long>($"SELECT count(*) FROM audit.entries WHERE \"Action\" IN {LifecycleActions}");

    private static bool HasError(JsonElement problem, string field) =>
        problem.GetProperty("errors").EnumerateObject().Any(error => string.Equals(error.Name, field, StringComparison.OrdinalIgnoreCase));

    private static void AssertHasNoAmounts(string text)
    {
        Assert.DoesNotContain("\"prices\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"total\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("39517", text, StringComparison.Ordinal);
        Assert.DoesNotContain("79034", text, StringComparison.Ordinal);
    }

    private void AssertLogsNeverContain(string marker)
    {
        Assert.NotEmpty(Factory.Logs.Events);
        foreach (var logEvent in Factory.Logs.Events)
        {
            Assert.DoesNotContain(marker, logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.DoesNotContain(marker, string.Join(' ', logEvent.Properties.Values), StringComparison.Ordinal);
            Assert.DoesNotContain(marker, logEvent.Exception?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }
    }

    private static void DisposeAll(IEnumerable<HttpResponseMessage> responses)
    {
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }
}
