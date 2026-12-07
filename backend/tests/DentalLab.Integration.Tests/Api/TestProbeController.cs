using DentalLab.Application.Common;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DentalLab.Integration.Tests.Api;

/// <summary>
/// Test-only endpoints that exercise the API infrastructure (errors, validation, pagination,
/// logging). They are added only by <see cref="TestApiFactory"/>; the application has no such routes.
/// </summary>
[ApiController]
[Route("api/test-probe")]
[AllowAnonymous] // Test-only: infrastructure probes; authorization has its own tests (and every action must declare it, T07).
[IgnoreAntiforgeryToken] // Test-only: these endpoints exercise error handling; antiforgery has its own tests.
[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "MVC actions must be instance methods.")]
public sealed partial class TestProbeController(ILogger<TestProbeController> logger) : ControllerBase
{
    public const string SecretExceptionText = "Host=db;Password=very-secret-value";

    private static readonly int[] AllItems = [.. Enumerable.Range(1, 45)];

    [HttpGet("items")]
    public ActionResult<PagedResult<int>> Items([FromQuery] PageRequest paging)
    {
        ArgumentNullException.ThrowIfNull(paging);
        var items = AllItems.Skip(paging.Skip).Take(paging.PageSize).ToList();
        return new PagedResult<int>(items, paging.Page, paging.PageSize, AllItems.Length);
    }

    [HttpPost("commands")]
    public ActionResult<ProbeCommand> Create(ProbeCommand command) => command;

    [HttpGet("status/{statusCode:int}")]
    public IActionResult Status(int statusCode) => StatusCode(statusCode);

    [HttpGet("throw")]
    public IActionResult Throw() => throw new InvalidOperationException(SecretExceptionText);

    [HttpGet("concurrency")]
    public IActionResult Concurrency() => throw new DbUpdateConcurrencyException("Row changed.");

    [HttpGet("log")]
    public IActionResult Log()
    {
        LogSensitiveValues(logger, "plain-password", "AB-123", "Host=db;Password=x", "visible-value");
        return NoContent();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Probe {Password} {PatientReference} {ConnectionString} {Harmless}")]
    private static partial void LogSensitiveValues(ILogger logger, string password, string patientReference, string connectionString, string harmless);
}

/// <summary>Test-only request body.</summary>
public sealed record ProbeCommand(string Name, int Quantity);

/// <summary>Test-only validator, registered only in tests.</summary>
public sealed class ProbeCommandValidator : AbstractValidator<ProbeCommand>
{
    public ProbeCommandValidator()
    {
        RuleFor(command => command.Name).NotEmpty();
        RuleFor(command => command.Quantity).GreaterThan(0);
    }
}
