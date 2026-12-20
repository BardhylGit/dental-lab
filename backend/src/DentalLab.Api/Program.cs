using DentalLab.Api.Audit;
using DentalLab.Api.Billing;
using DentalLab.Api.Catalog;
using DentalLab.Api.Configuration;
using DentalLab.Api.Customers;
using DentalLab.Api.Documents;
using DentalLab.Api.Settings;
using DentalLab.Api.ErrorHandling;
using DentalLab.Api.Identity;
using DentalLab.Api.Inventory;
using DentalLab.Api.Logging;
using DentalLab.Api.Orders;
using DentalLab.Api.Quotations;
using DentalLab.Api.Reporting;
using DentalLab.Api.Validation;
using DentalLab.Application.Common;
using DentalLab.Infrastructure.Persistence;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Serilog;

// "DentalLab.Api bootstrap-admin" creates the first administrator instead of starting the web server (T06).
var bootstrapAdmin = BootstrapAdminCommand.IsRequested(args, out var hostArgs);

var builder = WebApplication.CreateBuilder(hostArgs);

// Standard ASP.NET Core configuration (appsettings.json, appsettings.{Environment}.json,
// user-secrets in Development, environment variables, command line), plus, in Development only,
// the optional git-ignored appsettings.Local.json (above user-secrets, below environment variables),
// and the optional external secrets file under the configurable data root (D028).
builder.Configuration.AddDentalLabLocalSettings(builder.Environment.EnvironmentName, builder.Environment.ContentRootPath);
builder.Configuration.AddDentalLabSecretsFile(builder.Environment);

builder.AddDentalLabLogging();

// PostgreSQL through the single DbContext, connecting as the application user (D029).
// The database is never created or migrated here; migrations run only as an explicit deployment step (D030).
builder.Services.AddDentalLabPersistence(DatabaseConfiguration.GetRequiredConnectionString(builder.Configuration));

builder.Services.AddSingleton(TimeProvider.System);

// Identity, the authentication cookie, Data Protection and antiforgery (ADR 0003, D028, T06).
builder.Services.AddDentalLabDataProtection(builder.Configuration, builder.Environment);
builder.Services.AddDentalLabAuthentication();
builder.Services.AddDentalLabAntiforgery();

// Audit trail and laboratory settings (T09).
builder.Services.AddDentalLabAudit();
builder.Services.AddDentalLabSettings(builder.Configuration, builder.Environment);
builder.Services.AddDentalLabCustomers();
builder.Services.AddDentalLabCatalog();
builder.Services.AddDentalLabOrders();
builder.Services.AddDentalLabOrderAttachments(builder.Configuration);

// Quotation and invoice PDFs: renderer, write-once store, generation service and recovery loop (T19).
builder.Services.AddDentalLabDocuments(builder.Configuration);

// Quotations: drafts, idempotent issuance with numbering and PDF snapshot, cancellation (T20).
builder.Services.AddDentalLabQuotations();

// Invoices: direct and order drafts, idempotent issuance with order revalidation and links (T23).
builder.Services.AddDentalLabBilling();

// Materials, categories, suppliers, optional costs and batches (T28).
builder.Services.AddDentalLabInventory();

// Dashboard: read-only operational and per-currency financial indicators (T31).
builder.Services.AddDentalLabReporting();

builder.Services.AddDentalLabProblemDetails();
builder.Services.AddValidatorsFromAssemblyContaining<PageRequestValidator>();
builder.Services.AddControllers(options =>
{
    options.Filters.Add<FluentValidationFilter>();
    options.AddDentalLabAntiforgeryFilters();

    // Deny by default (T07): an action without [Authorize], [RequirePermission] or [AllowAnonymous] is never reachable.
    options.AddDentalLabDefaultDeny();
});
builder.Services.AddDentalLabOpenApi();
builder.Services.AddDentalLabCors(builder.Configuration, builder.Environment);
builder.Services.AddDentalLabHsts();
builder.Services.AddHealthChecks().AddDbContextCheck<DentalLabDbContext>("database", tags: [HealthTags.Ready]);

var app = builder.Build();

if (bootstrapAdmin)
{
    return await BootstrapAdminCommand.RunAsync(app.Services, app.Configuration, Console.Out);
}

app.UseMiddleware<CorrelationIdMiddleware>();

// nosniff, no framing, no referrer, deny-all CSP, no-store by default; HSTS outside Development (T32).
app.UseDentalLabSecurityHeaders();
app.UseSerilogRequestLogging(options => LoggingConfiguration.ConfigureRequestLogging(options, app.Services));
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors(CorsConfiguration.PolicyName);
app.UseAuthentication();
app.UseAuthorization();

// Liveness: the process is up; never touches PostgreSQL. Anonymous by design.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

// Readiness: PostgreSQL is reachable (connect only; never creates or migrates the database). Anonymous by design.
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(HealthTags.Ready) }).AllowAnonymous();

// The API contract (OpenAPI 3) at /openapi/v1.json, outside Production. Anonymous by design.
if (!app.Environment.IsProduction())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapControllers();

await app.RunAsync();
return 0;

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
