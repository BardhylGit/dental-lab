using System.Net;

namespace DentalLab.Integration.Tests;

public sealed class HealthEndpointTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task HealthEndpointReturnsHealthyWithoutDetails()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", body);
    }

    [Fact]
    public async Task ApiDoesNotServeFrontendFallback()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/orders/some-client-route", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
