using DentalLab.Api.Configuration;
using DentalLab.Api.ErrorHandling;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Application.Settings;
using DentalLab.Infrastructure.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Settings;

/// <summary>
/// The laboratory settings and logo (T09). Requires <c>Settings.Manage</c>. Every change is audited.
/// </summary>
[ApiController]
[Route("api/settings")]
[RequirePermission(Permissions.SettingsManage)]
public sealed class SettingsController(SettingsService settings, LogoStore logos, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<LaboratorySettingsResponse>> Get(CancellationToken cancellationToken) =>
        await settings.GetAsync(cancellationToken);

    /// <summary>Replaces the settings (not the logo). 409 <c>concurrency_conflict</c> for a stale <c>version</c>.</summary>
    [HttpPut]
    public async Task<ActionResult<LaboratorySettingsResponse>> Update(UpdateLaboratorySettingsRequest request, CancellationToken cancellationToken) =>
        await settings.UpdateAsync(request, cancellationToken);

    /// <summary>
    /// Uploads a new logo (multipart field <c>file</c>): PNG or JPEG, identified by content, at most
    /// 1 MiB (413 <c>payload_too_large</c> above). Stored write-once under the data root.
    /// </summary>
    [HttpPut("logo")]
    [RequestSizeLimit(SettingsLimits.MaxLogoRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = SettingsLimits.MaxLogoRequestBytes)]
    public async Task<ActionResult<LaboratorySettingsResponse>> UploadLogo(IFormFile? file, CancellationToken cancellationToken)
    {
        if (!logos.IsConfigured)
        {
            return Problem(StatusCodes.Status503ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        }

        if (file is null || file.Length == 0)
        {
            return AdministrationResults.Problem(this, problemDetailsFactory, AdministrationResult.Invalid<Done>("file", "A logo file is required.").Error!);
        }

        if (file.Length > SettingsLimits.MaxLogoBytes)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, ErrorCodes.PayloadTooLarge);
        }

        using var buffer = new MemoryStream((int)file.Length);
        await file.CopyToAsync(buffer, cancellationToken);
        var result = await settings.ReplaceLogoAsync(buffer.ToArray(), cancellationToken);
        return result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>The current logo file; 404 when there is none.</summary>
    [HttpGet("logo")]
    public async Task<IActionResult> GetLogo(CancellationToken cancellationToken)
    {
        var logo = await settings.OpenLogoAsync(cancellationToken);
        if (logo is null)
        {
            return Problem(StatusCodes.Status404NotFound, ErrorCodes.NotFound);
        }

        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(logo.Value.Content, logo.Value.ContentType);
    }

    /// <summary>Removes the logo from the settings (the stored file is kept).</summary>
    [HttpDelete("logo")]
    public async Task<ActionResult<LaboratorySettingsResponse>> RemoveLogo(CancellationToken cancellationToken) =>
        await settings.RemoveLogoAsync(cancellationToken);

    private ObjectResult Problem(int status, string code)
    {
        var problem = problemDetailsFactory.CreateProblemDetails(HttpContext, status);
        problem.Title ??= Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status);
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}

public static class SettingsConfiguration
{
    /// <summary>Registers the settings service and the logo store under <c>{DataRoot}/files</c>.</summary>
    public static IServiceCollection AddDentalLabSettings(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);

        var dataRoot = DataRootConfiguration.ResolveDataRoot(configuration, environment);
        services.AddSingleton(new FileStorageOptions(dataRoot is null ? null : Path.Combine(dataRoot, "files")));
        services.AddSingleton<LogoStore>();
        services.AddScoped<SettingsService>();
        return services;
    }
}
