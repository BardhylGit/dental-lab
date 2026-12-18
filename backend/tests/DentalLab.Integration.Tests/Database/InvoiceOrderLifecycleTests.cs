using System.Net;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>Orders on an active issued invoice (T23, D005, D012): only <c>Ready → Delivered</c> and non-financial changes remain.</summary>
public sealed partial class InvoiceTests
{
    [Fact]
    public async Task AnActivelyInvoicedOrderMayOnlyBeDeliveredUntilTheInvoiceIsCancelled()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var technician = await CreateUserAsync("tech", await CreateRoleAsync("Teknik", Permissions.OrdersView));
        var ready = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var delivered = await OrderInAsync(admin, setup.CustomerId, D, Line(setup.ModelId, 1));
        var invoice = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(ready), Id(delivered)));

        // Issuance never changes an order (status or version).
        ready = await GetJsonAsync(admin, $"/api/orders/{Id(ready)}");
        delivered = await GetJsonAsync(admin, $"/api/orders/{Id(delivered)}");
        Assert.Equal(R, ready.GetProperty("status").GetString());
        Assert.Equal(D, delivered.GetProperty("status").GetString());

        var readyLine = ready.GetProperty("items")[0].GetProperty("id").GetGuid();
        var rejected = new (HttpMethod Method, string Path, object Body, string Code)[]
        {
            (HttpMethod.Put, $"/api/orders/{Id(ready)}/items", new { items = new[] { new { id = readyLine, productId = setup.CrownId, quantity = 2 } }, version = Version(ready) }, "order_invoiced"),
            (HttpMethod.Put, $"/api/orders/{Id(ready)}/items", new { items = new[] { new { id = readyLine, productId = setup.CrownId, quantity = 1, shade = "A3" } }, version = Version(ready) }, "order_invoiced"),
            (HttpMethod.Post, $"/api/orders/{Id(ready)}/status", new { status = IP, version = Version(ready) }, "order_invoiced"), // rework
            (HttpMethod.Post, $"/api/orders/{Id(ready)}/cancel", new { reason = "Gabim", version = Version(ready) }, "order_invoiced"),
            (HttpMethod.Post, $"/api/orders/{Id(delivered)}/reopen", new { reason = "Riparim", version = Version(delivered) }, "order_invoiced"),
            (HttpMethod.Post, $"/api/orders/{Id(delivered)}/cancel", new { reason = "Gabim", version = Version(delivered) }, "order_transition_not_allowed"), // never allowed from Delivered (D005)
        };
        foreach (var (method, path, body, code) in rejected)
        {
            using var response = await SendAsync(admin, method, path, body);
            await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, code);
        }

        Assert.Equal(ready.GetRawText(), (await GetJsonAsync(admin, $"/api/orders/{Id(ready)}")).GetRawText());
        Assert.Equal(delivered.GetRawText(), (await GetJsonAsync(admin, $"/api/orders/{Id(delivered)}")).GetRawText());
        Assert.Equal(0L, await Database.ScalarAsync<long>(
            $"SELECT count(*) FROM audit.entries WHERE \"EntityId\" IN ('{Id(ready)}', '{Id(delivered)}') AND \"Action\" IN ('order.items_updated', 'order.cancelled', 'order.reopened') "));

        // Non-financial changes and Ready → Delivered still work.
        using (var details = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(ready)}", new { patientReference = PatientMarker, receivedDate = "2026-12-03", notes = "Pas faturimit", version = Version(ready) }))
        {
            Assert.Equal(HttpStatusCode.OK, details.StatusCode);
            ready = await JsonAsync(details);
        }

        using (var assign = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(ready)}/assignments", new { assigneeIds = new[] { technician }, version = Version(ready) }))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
            ready = await JsonAsync(assign);
        }

        ready = await ChangeStatusAsync(admin, ready, D);
        Assert.Equal(D, ready.GetProperty("status").GetString());

        // The invoice is unchanged by all of it.
        Assert.Equal(invoice.GetRawText(), (await GetJsonAsync(admin, $"/api/invoices/{Id(invoice)}")).GetRawText());

        // After the invoice is cancelled (T24, simulated by its status) the normal rules return.
        await Database.ExecuteAsync($"UPDATE billing.invoices SET \"Status\" = 'Cancelled' WHERE \"Id\" = '{Id(invoice)}'");
        using (var reopen = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(ready)}/reopen", new { reason = "Riparim", version = Version(ready) }))
        {
            Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
            ready = await JsonAsync(reopen);
        }

        using (var edit = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(ready)}/items", new { items = new[] { new { id = readyLine, productId = setup.CrownId, quantity = 2 } }, version = Version(ready) }))
        {
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        }

        using (var cancel = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(delivered)}/cancel", new { reason = "Anulim pas faturës", version = Version(delivered) }))
        {
            await ProblemDetailsAssert.IsProblemAsync(cancel, HttpStatusCode.Conflict, "order_transition_not_allowed"); // Delivered can't be cancelled anyway (D005)
        }

        using (var reopenDelivered = await SendAsync(admin, HttpMethod.Post, $"/api/orders/{Id(delivered)}/reopen", new { reason = "Riparim", version = Version(delivered) }))
        {
            Assert.Equal(HttpStatusCode.OK, reopenDelivered.StatusCode);
        }
    }
}
