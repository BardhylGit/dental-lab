using System.Net;
using System.Text.Json;
using DentalLab.Application.Identity;
using DentalLab.Integration.Tests.Api;

namespace DentalLab.Integration.Tests.Database;

/// <summary>
/// T22 backend additions for the quotation UI: the source-quotation reference in the order details
/// (only for <c>Quotations.View</c>, id and number only) and the quotation-editor price preview
/// (<c>Quotations.Manage</c> + <c>Prices.View</c>, no order permission).
/// </summary>
public sealed partial class QuotationTests
{
    private static readonly string[] ReferenceProperties = ["id", "number"];

    [Fact]
    public async Task OrderDetailsNameTheSourceQuotationOnlyForQuotationViewers()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await SetLaboratoryNameAsync();
        var quotation = await IssueAsync(admin, await CreateQuotationAsync(admin, Direct(setup.CustomerId, Line(setup.ModelId, 2))));
        JsonElement converted;
        using (var response = await SendKeyedAsync(admin, HttpMethod.Post, $"/api/quotations/{Id(quotation)}/convert-to-order", new { version = Version(quotation) }, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            converted = await JsonAsync(response);
        }

        var number = quotation.GetProperty("number").GetString();
        var direct = await CreateOrderAsync(admin, setup.CustomerId, Line(setup.ModelId, 1));

        // A quotation viewer sees the reference (id and number only), with or without Prices.View.
        var details = await GetJsonAsync(admin, $"/api/orders/{Id(converted)}");
        var source = details.GetProperty("sourceQuotation");
        Assert.Equal(Id(quotation), source.GetProperty("id").GetGuid());
        Assert.Equal(number, source.GetProperty("number").GetString());
        Assert.Equal(ReferenceProperties, source.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, (await GetJsonAsync(admin, $"/api/orders/{Id(direct)}")).GetProperty("sourceQuotation").ValueKind);

        await CreateUserAsync("viewer", await CreateRoleAsync("Shikues preventivash", Permissions.OrdersView, Permissions.QuotationsView));
        var viewer = await GetJsonAsync(await SignInAsync("viewer"), $"/api/orders/{Id(converted)}");
        Assert.Equal(Id(quotation), viewer.GetProperty("sourceQuotation").GetProperty("id").GetGuid());
        Assert.False(viewer.TryGetProperty("total", out _));

        // Without Quotations.View the reference is null (nothing about the quotation is revealed).
        await CreateUserAsync("orders", await CreateRoleAsync("Vetëm porosi", Permissions.OrdersView, Permissions.PricesView));
        using (var response = await GetAsync(await SignInAsync("orders"), $"/api/orders/{Id(converted)}"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(Id(quotation).ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(number!, text, StringComparison.Ordinal);
            Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(text).RootElement.GetProperty("sourceQuotation").ValueKind);
        }

        // The order list contract is unchanged (no per-row reference).
        var list = await GetJsonAsync(admin, "/api/orders");
        Assert.All(list.GetProperty("items").EnumerateArray(), row => Assert.False(row.TryGetProperty("sourceQuotation", out _)));

        // Mutation responses don't carry it; the link itself is unchanged and the details still name it.
        using (var update = await SendAsync(admin, HttpMethod.Put, $"/api/orders/{Id(converted)}", new
        {
            dentistId = (Guid?)null,
            patientReference = (string?)null,
            receivedDate = details.GetProperty("receivedDate").GetString(),
            dueDate = (string?)null,
            notes = "Shënim",
            version = Version(details),
        }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            Assert.Equal(JsonValueKind.Null, (await JsonAsync(update)).GetProperty("sourceQuotation").ValueKind);
        }

        Assert.Equal(Id(quotation), (await GetJsonAsync(admin, $"/api/orders/{Id(converted)}")).GetProperty("sourceQuotation").GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task TheQuotationPricePreviewNeedsQuotationsManageAndPricesViewOnly()
    {
        await CreateAdministratorAsync("admin");
        var admin = await SignInAsync("admin");
        var setup = await SetUpAsync(admin);
        await CreateCustomerPriceAsync(admin, setup.CustomerId, setup.CrownId, "ALL", 0);
        var path = $"/api/quotations/price-preview?customerId={setup.CustomerId}&currency=ALL&productIds={setup.CrownId}&productIds={setup.ModelId}&productIds={setup.UnpricedId}";

        // A quotation editor without any order permission gets the same answer as order entry.
        await CreateUserAsync("drafter", await CreateRoleAsync("Hartues", Permissions.QuotationsManage, Permissions.PricesView));
        var drafter = await SignInAsync("drafter");
        var preview = (await GetJsonAsync(drafter, path)).EnumerateArray().ToDictionary(item => item.GetProperty("productId").GetGuid());
        Assert.Equal("0", preview[setup.CrownId].GetProperty("suggestedPrice").GetRawText()); // an explicit zero customer price
        Assert.Equal("Customer", preview[setup.CrownId].GetProperty("source").GetString());
        Assert.Equal("39517", preview[setup.CrownId].GetProperty("standardPrice").GetRawText());
        Assert.Equal("4321", preview[setup.ModelId].GetProperty("suggestedPrice").GetRawText());
        Assert.Equal("Standard", preview[setup.ModelId].GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, preview[setup.UnpricedId].GetProperty("suggestedPrice").ValueKind); // missing, never zero
        Assert.Equal(JsonValueKind.Null, preview[setup.UnpricedId].GetProperty("source").ValueKind);

        // EUR: no fallback to the ALL price.
        var eur = await GetJsonAsync(drafter, $"/api/quotations/price-preview?customerId={setup.CustomerId}&currency=EUR&productIds={setup.ModelId}");
        Assert.Equal(JsonValueKind.Null, eur[0].GetProperty("suggestedPrice").ValueKind);

        // The order preview stays closed to this user, and nothing is broadened.
        using (var orderPreview = await GetAsync(drafter, path.Replace("/api/quotations/", "/api/orders/", StringComparison.Ordinal)))
        {
            await ProblemDetailsAssert.IsProblemAsync(orderPreview, HttpStatusCode.Forbidden, "forbidden");
        }

        await CreateUserAsync("noPrices", await CreateRoleAsync("Hartues pa çmime", Permissions.QuotationsManage));
        await CreateUserAsync("reader", await CreateRoleAsync("Lexues", Permissions.QuotationsView, Permissions.PricesView, Permissions.OrdersCreate));
        foreach (var name in new[] { "noPrices", "reader" })
        {
            using var forbidden = await GetAsync(await SignInAsync(name), path);
            var text = await forbidden.Content.ReadAsStringAsync();
            await ProblemDetailsAssert.IsProblemAsync(forbidden, HttpStatusCode.Forbidden, "forbidden");
            Assert.DoesNotContain("39517", text, StringComparison.Ordinal);
            Assert.DoesNotContain("4321", text, StringComparison.Ordinal);
        }

        using (var anonymous = await GetAsync(NewClient(), path))
        {
            await ProblemDetailsAssert.IsProblemAsync(anonymous, HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var invalid = await GetAsync(drafter, $"/api/quotations/price-preview?customerId={setup.CustomerId}&currency=USD&productIds={setup.ModelId}"))
        {
            var problem = await ProblemDetailsAssert.IsProblemAsync(invalid, HttpStatusCode.BadRequest, "validation_failed");
            Assert.Contains(problem.GetProperty("errors").EnumerateObject(), error => string.Equals(error.Name, "currency", StringComparison.OrdinalIgnoreCase));
        }

        // Read-only: nothing is stored or audited.
        Assert.Equal(0L, await Database.ScalarAsync<long>("SELECT count(*) FROM quotations.quotations"));
    }
}
