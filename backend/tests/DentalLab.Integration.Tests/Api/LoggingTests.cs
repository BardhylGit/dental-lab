using System.Globalization;
using System.Net;
using Serilog.Events;

namespace DentalLab.Integration.Tests.Api;

/// <summary>Structured logging: correlation ids, redaction, and no bodies, headers, cookies or query strings.</summary>
public sealed class LoggingTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task SensitivePropertiesAreRedactedAndOthersKept()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/test-probe/log", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var probe = _factory.Logs.Events.Single(e => e.MessageTemplate.Text.StartsWith("Probe ", StringComparison.Ordinal));
        Assert.Equal("\"***\"", probe.Properties["Password"].ToString());
        Assert.Equal("\"***\"", probe.Properties["PatientReference"].ToString());
        Assert.Equal("\"***\"", probe.Properties["ConnectionString"].ToString());
        Assert.Equal("\"visible-value\"", probe.Properties["Harmless"].ToString());
        Assert.DoesNotContain("plain-password", probe.RenderMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequestsAreLoggedOnceWithCorrelationIdAndWithoutQueryHeadersOrBodies()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/test-probe/items?page=1&patientReference=AB-123");
        request.Headers.Add("Cookie", "session=cookie-secret-value");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer auth-secret-value");

        using var response = await client.SendAsync(request);

        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        var requestLog = _factory.Logs.Events.Single(e => e.Properties.ContainsKey("RequestPath") && e.Properties.ContainsKey("StatusCode"));
        Assert.Equal(LogEventLevel.Information, requestLog.Level);
        Assert.Equal("\"/api/test-probe/items\"", requestLog.Properties["RequestPath"].ToString());
        Assert.Equal($"\"{correlationId}\"", requestLog.Properties["CorrelationId"].ToString());

        var everything = string.Join("\n", _factory.Logs.Events.Select(e => e.RenderMessage(CultureInfo.InvariantCulture) + " " + string.Join(" ", e.Properties.Values)));
        Assert.DoesNotContain("AB-123", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("cookie-secret-value", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("auth-secret-value", everything, StringComparison.Ordinal);
    }
}
