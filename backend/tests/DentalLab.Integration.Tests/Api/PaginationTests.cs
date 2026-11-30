using System.Net;
using System.Text.Json;

namespace DentalLab.Integration.Tests.Api;

/// <summary>Server-side pagination contract: query binding, result shape and bounds.</summary>
public sealed class PaginationTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task DefaultPageIsTheFirstTwentyItems()
    {
        var page = await GetPageAsync("/api/test-probe/items");

        Assert.Equal(1, page.GetProperty("page").GetInt32());
        Assert.Equal(20, page.GetProperty("pageSize").GetInt32());
        Assert.Equal(45, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(3, page.GetProperty("totalPages").GetInt32());
        Assert.Equal(Enumerable.Range(1, 20), page.GetProperty("items").EnumerateArray().Select(i => i.GetInt32()));
    }

    [Fact]
    public async Task LastPageReturnsTheRemainingItems()
    {
        var page = await GetPageAsync("/api/test-probe/items?page=3&pageSize=20");

        Assert.Equal(Enumerable.Range(41, 5), page.GetProperty("items").EnumerateArray().Select(i => i.GetInt32()));
    }

    [Theory]
    [InlineData("page=0", "page")]
    [InlineData("pageSize=0", "pageSize")]
    [InlineData("pageSize=101", "pageSize")]
    [InlineData("page=1000001", "page")]
    public async Task OutOfRangeParametersReturnValidationProblem(string query, string field)
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/test-probe/items?" + query, UriKind.Relative));

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
    }

    private async Task<JsonElement> GetPageAsync(string url)
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }
}
