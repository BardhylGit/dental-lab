using DentalLab.Api.Configuration;
using DentalLab.Api.ErrorHandling;
using DentalLab.Api.Logging;
using DentalLab.Api.Validation;
using DentalLab.Application.Common;
using DentalLab.Infrastructure.Persistence;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Standard ASP.NET Core configuration (appsettings.json, appsettings.{Environment}.json,
// user-secrets in Development, environment variables, command line), plus the optional
// external secrets file under the configurable data root (D028).
builder.Configuration.AddDentalLabSecretsFile(builder.Environment);

builder.AddDentalLabLogging();

// PostgreSQL through the single DbContext, connecting as the application user (D029).
// The database is never created or migrated here; migrations run only as an explicit deployment step (D030).
builder.Services.AddDentalLabPersistence(DatabaseConfiguration.GetRequiredConnectionString(builder.Configuration));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDentalLabProblemDetails();
builder.Services.AddValidatorsFromAssemblyContaining<PageRequestValidator>();
builder.Services.AddControllers(options => options.Filters.Add<FluentValidationFilter>());
builder.Services.AddDentalLabOpenApi();
builder.Services.AddDentalLabCors(builder.Configuration, builder.Environment);
builder.Services.AddHealthChecks().AddDbContextCheck<DentalLabDbContext>("database", tags: [HealthTags.Ready]);

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging(options => LoggingConfiguration.ConfigureRequestLogging(options, app.Services));
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors(CorsConfiguration.PolicyName);

// Liveness: the process is up; never touches PostgreSQL.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });

// Readiness: PostgreSQL is reachable (connect only; never creates or migrates the database).
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(HealthTags.Ready) });

// The API contract (OpenAPI 3) at /openapi/v1.json, outside Production.
if (!app.Environment.IsProduction())
{
    app.MapOpenApi();
}

app.MapControllers();

app.Run();

/// <summary>Entry point, made public so integration tests can host the API in memory.</summary>
public partial class Program
{
    protected Program()
    {
    }
}

/// <summary>Health check tags.</summary>
internal static class HealthTags
{
    public const string Ready = "ready";
}
