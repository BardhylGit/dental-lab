using Microsoft.OpenApi.Models;

namespace DentalLab.Api.Configuration;

/// <summary>
/// The API contract as an OpenAPI 3 document (<c>/openapi/v1.json</c>, outside Production).
/// The error contracts are shared schema components (<see cref="ProblemSchemaId"/>,
/// <see cref="ValidationProblemSchemaId"/>), and every operation documents its standard 400 and 500
/// responses by reference, next to the success responses inferred from the controllers.
/// </summary>
public static class OpenApiConfiguration
{
    public const string ProblemSchemaId = "ApiProblemDetails";
    public const string ValidationProblemSchemaId = "ApiValidationProblemDetails";

    private const string ProblemContentType = "application/problem+json";

    public static IServiceCollection AddDentalLabOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "DentalLab API";
                document.Components ??= new OpenApiComponents();
                document.Components.Schemas.TryAdd(ProblemSchemaId, ProblemSchema(includeErrors: false));
                document.Components.Schemas.TryAdd(ValidationProblemSchemaId, ProblemSchema(includeErrors: true));
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, _, _) =>
            {
                operation.Responses.TryAdd("400", ProblemResponse(
                    ValidationProblemSchemaId,
                    "Invalid request (code validation_failed, with 'errors' by JSON field name, or bad_request)."));
                operation.Responses.TryAdd("500", ProblemResponse(
                    ProblemSchemaId,
                    "Unexpected server error (code internal_error). No internal details are returned."));
                return Task.CompletedTask;
            });
        });
        return services;
    }

    private static OpenApiResponse ProblemResponse(string schemaId, string description) => new()
    {
        Description = description,
        Content =
        {
            [ProblemContentType] = new OpenApiMediaType
            {
                Schema = new OpenApiSchema { Reference = new OpenApiReference { Type = ReferenceType.Schema, Id = schemaId } },
            },
        },
    };

    private static OpenApiSchema ProblemSchema(bool includeErrors)
    {
        var schema = new OpenApiSchema
        {
            Type = "object",
            Description = "RFC 9457 problem details with a stable error code and the request's correlation id.",
            Required = new HashSet<string> { "status", "title", "code", "correlationId" },
            Properties =
            {
                ["type"] = new OpenApiSchema { Type = "string" },
                ["title"] = new OpenApiSchema { Type = "string" },
                ["status"] = new OpenApiSchema { Type = "integer", Format = "int32" },
                ["detail"] = new OpenApiSchema { Type = "string", Nullable = true },
                ["instance"] = new OpenApiSchema { Type = "string" },
                ["traceId"] = new OpenApiSchema { Type = "string" },
                ["code"] = new OpenApiSchema { Type = "string", Description = "Stable machine-readable error code." },
                ["correlationId"] = new OpenApiSchema { Type = "string", Description = "Matches the X-Correlation-ID response header and the logs." },
            },
        };

        if (includeErrors)
        {
            schema.Properties["errors"] = new OpenApiSchema
            {
                Type = "object",
                Description = "Validation messages by JSON field name (code validation_failed).",
                AdditionalProperties = new OpenApiSchema { Type = "array", Items = new OpenApiSchema { Type = "string" } },
            };
        }

        return schema;
    }
}
