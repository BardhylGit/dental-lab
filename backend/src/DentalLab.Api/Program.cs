using DentalLab.Api.Configuration;

var builder = WebApplication.CreateBuilder(args);

// Standard ASP.NET Core configuration (appsettings.json, appsettings.{Environment}.json,
// user-secrets in Development, environment variables, command line), plus the optional
// external secrets file under the configurable data root (D028).
builder.Configuration.AddDentalLabSecretsFile(builder.Environment);

builder.Services.AddHealthChecks();

var app = builder.Build();

// Liveness only; returns "Healthy" with no sensitive data. Readiness checks are added in T04.
app.MapHealthChecks("/health");

app.Run();

/// <summary>Entry point, made public so integration tests can host the API in memory.</summary>
public partial class Program
{
    protected Program()
    {
    }
}
