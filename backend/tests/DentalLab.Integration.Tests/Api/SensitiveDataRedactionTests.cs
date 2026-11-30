using System.Globalization;
using DentalLab.Api.Logging;
using Serilog;
using Serilog.Events;

namespace DentalLab.Integration.Tests.Api;

/// <summary>Redaction of sensitive properties at any depth: structures, sequences and dictionaries.</summary>
public sealed class SensitiveDataRedactionTests
{
    [Fact]
    public void NestedStructuresSequencesAndDictionariesAreRedacted()
    {
        var sink = new CollectingLogSink();
        using (var logger = new LoggerConfiguration().Enrich.With<SensitiveDataRedactionEnricher>().WriteTo.Sink(sink).CreateLogger())
        {
            var payload = new
            {
                UserName = "dr-smith",
                Credentials = new { Password = "nested-password", ApiKey = "nested-api-key" },
                Sessions = new[] { new { AccessToken = "token-in-array", Device = "tablet" } },
                Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer header-secret", ["Accept"] = "application/json" },
                Order = new { PatientReference = "AB-123", Notes = new { Connection_String = "Host=db;Password=x" } },
            };
            logger.Information("Payload {@Payload}", payload);
        }

        var rendered = sink.Events.Single().RenderMessage(CultureInfo.InvariantCulture);

        foreach (var secret in new[] { "nested-password", "nested-api-key", "token-in-array", "header-secret", "AB-123", "Host=db" })
        {
            Assert.DoesNotContain(secret, rendered, StringComparison.Ordinal);
        }

        foreach (var kept in new[] { "dr-smith", "tablet", "application/json" })
        {
            Assert.Contains(kept, rendered, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SensitiveTopLevelStructureIsMaskedWhole()
    {
        var sink = new CollectingLogSink();
        using (var logger = new LoggerConfiguration().Enrich.With<SensitiveDataRedactionEnricher>().WriteTo.Sink(sink).CreateLogger())
        {
            logger.Information("Login {@ClientSecret}", new { Id = "x", Value = "y" });
        }

        Assert.Equal("\"***\"", sink.Events.Single().Properties["ClientSecret"].ToString());
    }

    [Theory]
    [InlineData("password", true)]
    [InlineData("UserPassword", true)]
    [InlineData("connection_string", true)]
    [InlineData("X-XSRF-TOKEN", true)]
    [InlineData("Cookie", true)]
    [InlineData("RequestPath", false)]
    [InlineData("StatusCode", false)]
    [InlineData("CorrelationId", false)]
    public void SensitiveNamesAreRecognized(string name, bool sensitive)
    {
        Assert.Equal(sensitive, SensitiveDataRedactionEnricher.IsSensitive(name));
    }

    [Fact]
    public void NonSensitiveEventsAreLeftUnchanged()
    {
        var sink = new CollectingLogSink();
        using (var logger = new LoggerConfiguration().Enrich.With<SensitiveDataRedactionEnricher>().WriteTo.Sink(sink).CreateLogger())
        {
            logger.Information("Order {OrderNumber} has {@Lines}", "ORD-2026-00001", new[] { new { Product = "Crown", Quantity = 2 } });
        }

        var logEvent = sink.Events.Single();
        Assert.Equal(LogEventLevel.Information, logEvent.Level);
        Assert.Contains("ORD-2026-00001", logEvent.RenderMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("Crown", logEvent.RenderMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
