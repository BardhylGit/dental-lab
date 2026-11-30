using System.Net;
using DentalLab.Api.Configuration;
using DentalLab.Api.Logging;
using Microsoft.Extensions.Hosting;

namespace DentalLab.Integration.Tests.Api;

/// <summary>Production file logging: JSON files under the data root, with bounded disk usage.</summary>
public sealed class LogFileTests
{
    [Fact]
    public void FileRetentionIsBounded()
    {
        const long maxTotalBytes = 2L * 1024 * 1024 * 1024;

        Assert.InRange(LoggingConfiguration.FileSizeLimitBytes, 1, maxTotalBytes);
        Assert.InRange(LoggingConfiguration.RetainedFileCount, 1, 366);
        Assert.True(LoggingConfiguration.FileSizeLimitBytes * LoggingConfiguration.RetainedFileCount <= maxTotalBytes);
    }

    [Fact]
    public async Task ProductionWritesStructuredJsonLogsUnderTheDataRoot()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), "dentallab-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var production = new TestApiFactory(
                dataRoot: dataRoot,
                environment: Environments.Production,
                settings: new Dictionary<string, string?> { [CorsConfiguration.AllowedOriginsKey + ":0"] = TestApiFactory.TrustedOrigin }))
            {
                using var client = production.CreateClient();
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/does-not-exist");
                request.Headers.Add("X-Correlation-ID", "log-file-check");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }

            var file = Assert.Single(Directory.GetFiles(Path.Combine(dataRoot, "logs"), "api-*.json"));
            var content = await ReadSharedAsync(file);
            Assert.Contains("\"CorrelationId\":\"log-file-check\"", content, StringComparison.Ordinal);
            Assert.Contains("\"RequestPath\":\"/api/does-not-exist\"", content, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, recursive: true);
            }
        }
    }

    private static async Task<string> ReadSharedAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
