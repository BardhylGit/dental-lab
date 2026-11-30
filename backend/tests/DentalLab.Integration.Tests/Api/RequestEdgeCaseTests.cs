using System.Net;
using System.Text;
using System.Text.Json;

namespace DentalLab.Integration.Tests.Api;

/// <summary>T04 review: ProblemDetails for malformed input, correlation edge cases and paging boundaries.</summary>
public sealed class RequestEdgeCaseTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task MissingRequiredBodyReturnsValidationProblem()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent(string.Empty, Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(new Uri("/api/test-probe/commands", UriKind.Relative), content);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task InvalidQueryParameterTypeReturnsValidationProblem()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/test-probe/items?page=abc", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task UnsupportedContentTypeReturnsProblem()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent("name=Crown", Encoding.UTF8, "text/plain");

        using var response = await client.PostAsync(new Uri("/api/test-probe/commands", UriKind.Relative), content);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.UnsupportedMediaType, "unsupported_media_type");
    }

    [Fact]
    public async Task MissingCorrelationHeaderGetsAGeneratedId()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Matches("^[0-9a-f]{32}$", response.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task EmptyCorrelationHeaderIsReplaced()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.TryAddWithoutValidation("X-Correlation-ID", string.Empty);

        using var response = await client.SendAsync(request);

        Assert.Matches("^[0-9a-f]{32}$", response.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task ConcurrentRequestsKeepTheirOwnCorrelationIds()
    {
        using var client = _factory.CreateClient();
        var ids = Enumerable.Range(1, 25).Select(i => $"concurrent-{i}").ToList();

        var responses = await Task.WhenAll(ids.Select(async id =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/test-probe/log");
            request.Headers.Add("X-Correlation-ID", id);
            using var response = await client.SendAsync(request);
            return (Sent: id, Echoed: response.Headers.GetValues("X-Correlation-ID").Single());
        }));

        Assert.All(responses, r => Assert.Equal(r.Sent, r.Echoed));

        // Each request's own log event (written inside the action) carries that request's id, exactly once.
        var logged = _factory.Logs.Events
            .Where(e => e.MessageTemplate.Text.StartsWith("Probe ", StringComparison.Ordinal))
            .Select(e => e.Properties["CorrelationId"].ToString().Trim('"'))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(ids.Order(StringComparer.Ordinal), logged);
    }

    [Fact]
    public async Task PageBeyondTheLastReturnsEmptyItemsWithTotals()
    {
        var page = await GetJsonAsync("/api/test-probe/items?page=10&pageSize=20");

        Assert.Empty(page.GetProperty("items").EnumerateArray());
        Assert.Equal(45, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(3, page.GetProperty("totalPages").GetInt32());
    }

    [Fact]
    public async Task MaximumAllowedPageAndSizeAreAccepted()
    {
        var page = await GetJsonAsync("/api/test-probe/items?page=1000000&pageSize=100");

        Assert.Equal(1_000_000, page.GetProperty("page").GetInt32());
        Assert.Equal(100, page.GetProperty("pageSize").GetInt32());
        Assert.Empty(page.GetProperty("items").EnumerateArray());
    }

    private async Task<JsonElement> GetJsonAsync(string url)
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }
}
