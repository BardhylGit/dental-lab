using System.Net;
using System.Text.Json;
using DentalLab.Api.Configuration;
using Microsoft.Extensions.Hosting;

namespace DentalLab.Integration.Tests.Api;

/// <summary>The API contract is published as an OpenAPI 3 document outside Production.</summary>
public sealed class OpenApiTests
{
    [Fact]
    public async Task OpenApiDocumentDescribesControllersAndErrorResponses()
    {
        await using var factory = new TestApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.StartsWith("3.", document.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        Assert.Equal("DentalLab API", document.GetProperty("info").GetProperty("title").GetString());

        var post = document.GetProperty("paths").GetProperty("/api/test-probe/commands").GetProperty("post");
        var responses = post.GetProperty("responses");

        // The inferred success response and its schema are still there.
        var success = responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema");
        Assert.EndsWith("/ProbeCommand", success.GetProperty("$ref").GetString(), StringComparison.Ordinal);

        // Errors reference the shared contracts.
        Assert.Equal("#/components/schemas/ApiValidationProblemDetails", ProblemRef(responses, "400"));
        Assert.Equal("#/components/schemas/ApiProblemDetails", ProblemRef(responses, "500"));

        var schemas = document.GetProperty("components").GetProperty("schemas");
        var problem = schemas.GetProperty("ApiProblemDetails").GetProperty("properties");
        Assert.True(problem.TryGetProperty("code", out _));
        Assert.True(problem.TryGetProperty("correlationId", out _));
        Assert.False(problem.TryGetProperty("errors", out _));
        Assert.True(schemas.GetProperty("ApiValidationProblemDetails").GetProperty("properties").TryGetProperty("errors", out _));
    }

    private static string? ProblemRef(JsonElement responses, string status) =>
        responses.GetProperty(status).GetProperty("content").GetProperty("application/problem+json").GetProperty("schema").GetProperty("$ref").GetString();

    [Fact]
    public async Task OpenApiDocumentIsNotPublishedInProduction()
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
                using var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative));

                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }
        finally
        {
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, recursive: true);
            }
        }
    }
}
