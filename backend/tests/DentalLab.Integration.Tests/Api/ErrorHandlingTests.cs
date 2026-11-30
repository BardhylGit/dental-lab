using System.Net;
using System.Text;
using DentalLab.Api.Configuration;
using Microsoft.Extensions.Hosting;
using Serilog.Events;

namespace DentalLab.Integration.Tests.Api;

/// <summary>Standardized ProblemDetails, stable codes, validation errors and exception sanitization.</summary>
public sealed class ErrorHandlingTests : IDisposable
{
    private readonly TestApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task UnknownRouteReturnsNotFoundProblem()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/does-not-exist", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.NotFound, "not_found");
    }

    [Theory]
    [InlineData(400, "bad_request")]
    [InlineData(401, "unauthorized")]
    [InlineData(403, "forbidden")]
    [InlineData(404, "not_found")]
    [InlineData(409, "conflict")]
    public async Task ErrorStatusCodesReturnStandardProblems(int status, string code)
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/test-probe/status/{status}", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, (HttpStatusCode)status, code);
    }

    [Fact]
    public async Task WrongMethodReturnsMethodNotAllowedProblem()
    {
        using var client = _factory.CreateClient();

        using var response = await client.DeleteAsync(new Uri("/api/test-probe/items", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.MethodNotAllowed, "method_not_allowed");
    }

    [Fact]
    public async Task FluentValidationFailuresReturnValidationProblemWithJsonFieldNames()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent("""{ "name": "", "quantity": 0 }""", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(new Uri("/api/test-probe/commands", UriKind.Relative), content);

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
        var errors = problem.GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.True(errors.TryGetProperty("quantity", out _));
    }

    [Fact]
    public async Task ValidRequestPassesValidation()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent("""{ "name": "Crown", "quantity": 2 }""", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(new Uri("/api/test-probe/commands", UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task MalformedJsonReturnsValidationProblem()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent("{ not json", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync(new Uri("/api/test-probe/commands", UriKind.Relative), content);

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task ConcurrencyExceptionReturnsConflictProblem()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/test-probe/concurrency", UriKind.Relative));

        await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.Conflict, "concurrency_conflict");
    }

    [Fact]
    public async Task UnhandledExceptionIsSanitizedAndLoggedWithCorrelationId()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/test-probe/throw", UriKind.Relative));

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.InternalServerError, "internal_error");
        AssertNoInternals(problem.GetRawText());

        var correlationId = problem.GetProperty("correlationId").GetString();
        var logged = _factory.Logs.Events.Single(e => e.Exception is InvalidOperationException);
        Assert.Equal(LogEventLevel.Error, logged.Level);
        Assert.Equal($"\"{correlationId}\"", logged.Properties["CorrelationId"].ToString());
    }

    [Fact]
    public async Task UnhandledExceptionIsSanitizedInProduction()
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
                using var response = await client.GetAsync(new Uri("/api/test-probe/throw", UriKind.Relative));

                var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.InternalServerError, "internal_error");
                AssertNoInternals(problem.GetRawText());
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

    [Fact]
    public async Task SafeIncomingCorrelationIdIsEchoed()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/does-not-exist");
        request.Headers.Add("X-Correlation-ID", "client-req.42");

        using var response = await client.SendAsync(request);

        var problem = await ProblemDetailsAssert.IsProblemAsync(response, HttpStatusCode.NotFound, "not_found");
        Assert.Equal("client-req.42", problem.GetProperty("correlationId").GetString());
    }

    [Theory]
    [InlineData("has spaces")]
    [InlineData("line\\nbreak")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789")]
    public async Task UnsafeIncomingCorrelationIdIsReplaced(string unsafeId)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.TryAddWithoutValidation("X-Correlation-ID", unsafeId);

        using var response = await client.SendAsync(request);

        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.NotEqual(unsafeId, correlationId);
        Assert.Matches("^[0-9a-f]{32}$", correlationId);
    }

    private static void AssertNoInternals(string body)
    {
        Assert.DoesNotContain(TestProbeController.SecretExceptionText, body, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
        Assert.DoesNotContain("TestProbeController", body, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", body, StringComparison.Ordinal);
        Assert.False(body.Contains("\"exception\"", StringComparison.OrdinalIgnoreCase), "exception details exposed");
    }
}
