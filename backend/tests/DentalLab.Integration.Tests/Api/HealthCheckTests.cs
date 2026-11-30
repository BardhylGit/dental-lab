using System.Net;

namespace DentalLab.Integration.Tests.Api;

/// <summary>Liveness never depends on PostgreSQL; readiness reports it (unreachable database here).</summary>
public sealed class HealthCheckTests : IDisposable
{
    // Points at a port where nothing listens: PostgreSQL is "down".
    private readonly TestApiFactory _factory = new(TestApiFactory.UnusedConnectionString);

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task LivenessIsHealthyWhenPostgresIsUnavailable()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ReadinessIsUnhealthyWhenPostgresIsUnavailable()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
    }
}
