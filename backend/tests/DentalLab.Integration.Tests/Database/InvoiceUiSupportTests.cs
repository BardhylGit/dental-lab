using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// T25 backend additions for the invoice UI: the non-financial <c>invoiced</c> flag on every order response,
/// the active-invoice reference in the order details (only for <c>Invoices.View</c>, id and number only),
/// and the direct-invoice price preview (<c>Invoices.Create</c> + <c>Prices.View</c>, no order permission).
/// </summary>
public sealed partial class InvoiceTests
{
    private static readonly string[] InvoiceReferenceProperties = ["id", "number"];

    [Fact]
    public async Task OrderDetailsFlagActivelyInvoicedOrdersAndNameTheInvoiceOnlyForInvoiceViewers()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var order = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.CrownId, 1));
        var other = await OrderInAsync(admin, setup.CustomerId, R, Line(setup.ModelId, 1));

        // Not invoiced: the flag is false and there is no reference.
        var details = await GetJsonAsync(admin, $"/api/orders/{Id(order)}");
        Assert.False(details.GetProperty("invoiced").GetBoolean());
        Assert.Equal(JsonValueKind.Null, details.GetProperty("activeInvoice").ValueKind);

        // A draft reserves nothing, so it doesn't count.
        var draft = await CreateFromOrdersAsync(admin, Id(order));
        Assert.False((await GetJsonAsync(admin, $"/api/orders/{Id(order)}")).GetProperty("invoiced").GetBoolean());

        var issued = await IssueAsync(admin, draft);
        var number = issued.GetProperty("number").GetString()!;
        details = await GetJsonAsync(admin, $"/api/orders/{Id(order)}");
        Assert.True(details.GetProperty("invoiced").GetBoolean());
        var reference = details.GetProperty("activeInvoice");
        Assert.Equal(Id(issued), reference.GetProperty("id").GetGuid());
        Assert.Equal(number, reference.GetProperty("number").GetString());
        Assert.Equal(InvoiceReferenceProperties, reference.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.False((await GetJsonAsync(admin, $"/api/orders/{Id(other)}")).GetProperty("invoiced").GetBoolean());

        // An invoice viewer without Prices.View sees the reference, never amounts.
        await CreateUserAsync("invoiceViewer", await CreateRoleAsync("Shikues faturash", Permissions.OrdersView, Permissions.InvoicesView));
        var invoiceViewer = await GetJsonAsync(await SignInAsync("invoiceViewer"), $"/api/orders/{Id(order)}");
        Assert.Equal(Id(issued), invoiceViewer.GetProperty("activeInvoice").GetProperty("id").GetGuid());
        Assert.False(invoiceViewer.TryGetProperty("total", out _));

        // Without Invoices.View only the non-financial flag is present: nothing about the invoice is revealed.
        await CreateUserAsync("orders", await CreateRoleAsync("Vetëm porosi", Permissions.OrdersView, Permissions.PricesView, Permissions.OrdersUpdateStatus));
        var ordersOnly = await SignInAsync("orders");
        using (var response = await GetAsync(ordersOnly, $"/api/orders/{Id(order)}"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(Id(issued).ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(number, text, StringComparison.Ordinal);
            var body = JsonDocument.Parse(text).RootElement;
            Assert.True(body.GetProperty("invoiced").GetBoolean());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("activeInvoice").ValueKind);
        }

        // Mutation responses carry the flag (still true after Ready → Delivered) but never the reference.
        using (var deliver = await SendAsync(ordersOnly, HttpMethod.Post, $"/api/orders/{Id(order)}/status", new { status = D, version = Version(details) }))
        {
            Assert.Equal(HttpStatusCode.OK, deliver.StatusCode);
            var delivered = await JsonAsync(deliver);
            Assert.True(delivered.GetProperty("invoiced").GetBoolean());
            Assert.Equal(JsonValueKind.Null, delivered.GetProperty("activeInvoice").ValueKind);
        }

        // The order list contract is unchanged (no per-row flag or reference).
        var list = await GetJsonAsync(admin, "/api/orders");
        Assert.All(list.GetProperty("items").EnumerateArray(), row =>
        {
            Assert.False(row.TryGetProperty("invoiced", out _));
            Assert.False(row.TryGetProperty("activeInvoice", out _));
        });

        // Cancelling the invoice releases the order: the flag and the reference go away.
        await CancelInvoiceAsync(admin, issued);
        details = await GetJsonAsync(admin, $"/api/orders/{Id(order)}");
        Assert.False(details.GetProperty("invoiced").GetBoolean());
        Assert.Equal(JsonValueKind.Null, details.GetProperty("activeInvoice").ValueKind);

        // Invoiced again: the reference names the new invoice, never the cancelled one.
        var again = await IssueAsync(admin, await CreateFromOrdersAsync(admin, Id(order), Id(other)));
        foreach (var id in new[] { Id(order), Id(other) })
        {
            var current = await GetJsonAsync(admin, $"/api/orders/{id}");
            Assert.True(current.GetProperty("invoiced").GetBoolean());
            Assert.Equal(Id(again), current.GetProperty("activeInvoice").GetProperty("id").GetGuid());
            Assert.Equal(again.GetProperty("number").GetString(), current.GetProperty("activeInvoice").GetProperty("number").GetString());
        }
    }

    [Fact]
    public async Task TheInvoicePricePreviewNeedsInvoicesCreateAndPricesViewOnly()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await CreateCustomerPriceAsync(admin, setup.CustomerId, setup.CrownId, "ALL", 0);
        var path = $"/api/invoices/price-preview?customerId={setup.CustomerId}&currency=ALL&productIds={setup.CrownId}&productIds={setup.ModelId}&productIds={setup.UnpricedId}";

        // An invoice clerk without any order or quotation permission gets the same answer as order entry.
        await CreateUserAsync("clerk", await CreateRoleAsync("Faturues", Permissions.InvoicesCreate, Permissions.PricesView));
        var clerk = await SignInAsync("clerk");
        var preview = (await GetJsonAsync(clerk, path)).EnumerateArray().ToDictionary(item => item.GetProperty("productId").GetGuid());
        Assert.Equal("0", preview[setup.CrownId].GetProperty("suggestedPrice").GetRawText()); // an explicit zero customer price
        Assert.Equal("Customer", preview[setup.CrownId].GetProperty("source").GetString());
        Assert.Equal("39517", preview[setup.CrownId].GetProperty("standardPrice").GetRawText());
        Assert.Equal("4321", preview[setup.ModelId].GetProperty("suggestedPrice").GetRawText());
        Assert.Equal("Standard", preview[setup.ModelId].GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, preview[setup.UnpricedId].GetProperty("suggestedPrice").ValueKind); // missing, never zero
        Assert.Equal(JsonValueKind.Null, preview[setup.UnpricedId].GetProperty("source").ValueKind);

        var orderPreview = (await GetJsonAsync(admin, path.Replace("/api/invoices/", "/api/orders/", StringComparison.Ordinal))).GetRawText();
        Assert.Equal(orderPreview, (await GetJsonAsync(clerk, path)).GetRawText());

        // EUR: the crown's EUR standard price, the model has none (no fallback to the ALL price).
        var eur = (await GetJsonAsync(clerk, $"/api/invoices/price-preview?customerId={setup.CustomerId}&currency=EUR&productIds={setup.CrownId}&productIds={setup.ModelId}"))
            .EnumerateArray().ToDictionary(item => item.GetProperty("productId").GetGuid());
        Assert.Equal("125.35", eur[setup.CrownId].GetProperty("suggestedPrice").GetRawText());
        Assert.Equal(JsonValueKind.Null, eur[setup.ModelId].GetProperty("suggestedPrice").ValueKind);

        // The order and quotation previews stay closed to this user.
        foreach (var other in new[] { "/api/orders/", "/api/quotations/" })
        {
            using var closed = await GetAsync(clerk, path.Replace("/api/invoices/", other, StringComparison.Ordinal));
            await ProblemDetailsAssert.IsProblemAsync(closed, HttpStatusCode.Forbidden, "forbidden");
        }

        await CreateUserAsync("noPrices", await CreateRoleAsync("Faturues pa çmime", Permissions.InvoicesCreate, Permissions.InvoicesView));
        await CreateUserAsync("reader", await CreateRoleAsync("Lexues", Permissions.InvoicesView, Permissions.PricesView, Permissions.OrdersCreate, Permissions.InvoicesCancel));
        foreach (var name in new[] { "noPrices", "reader" })
        {
            using var forbidden = await GetAsync(await SignInAsync(name), path);
            var text = await forbidden.Content.ReadAsStringAsync();
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
            AssertContainsNone(text, ["39517", "4321"]);
        }

        using (var anonymous = await GetAsync(NewClient(), path))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var invalid = await GetAsync(clerk, $"/api/invoices/price-preview?customerId={setup.CustomerId}&currency=USD&productIds={setup.ModelId}"))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(invalid, HttpStatusCode.BadRequest, "validation_failed");
            Assert.Contains(problem.GetProperty("errors").EnumerateObject(), error => string.Equals(error.Name, "currency", StringComparison.OrdinalIgnoreCase));
        }

        // Read-only: nothing is stored or audited.
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM billing.invoices"));
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM audit.entries WHERE \"Action\" LIKE 'invoice.%'"));
    }

    /// <summary>
    /// The order as stored: its complete JSON without the derived invoicing state (<c>invoiced</c>,
    /// <c>activeInvoice</c>), which issuing or cancelling an invoice changes by design. The state itself is
    /// asserted first, so "the order is unchanged" stays an exact comparison of every stored field.
    /// </summary>
    private static string StoredOrder(JsonElement order, bool invoiced)
    {
        Assert.Equal(invoiced, order.GetProperty("invoiced").GetBoolean());
        var node = JsonNode.Parse(order.GetRawText())!.AsObject();
        Assert.True(node.Remove("invoiced"));
        Assert.True(node.Remove("activeInvoice"));
        return node.ToJsonString();
    }
}
