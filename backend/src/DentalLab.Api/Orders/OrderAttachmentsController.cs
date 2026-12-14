using DentalLab.Api.ErrorHandling;
using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Application.Orders;
using DentalLab.Infrastructure.Orders;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace DentalLab.Api.Orders;

/// <summary>
/// Order attachments (T18, D018). Every endpoint needs <c>Orders.View</c> (access to the order) plus
/// <c>Attachments.View</c> to list and download or <c>Attachments.Manage</c> to upload and remove. An
/// attachment is only reachable through its own order (another order's id is 404). Files are never
/// served from a static path: downloads stream through this controller with
/// <c>Content-Disposition: attachment</c> and <c>nosniff</c>.
/// </summary>
[ApiController]
[Route("api/orders/{orderId:guid}/attachments")]
[RequirePermission(Permissions.OrdersView)]
public sealed partial class OrderAttachmentsController(
    OrderAttachmentService attachments,
    AttachmentStore store,
    AttachmentOptions options,
    ProblemDetailsFactory problemDetailsFactory,
    ILogger<OrderAttachmentsController> logger) : ControllerBase
{
    /// <summary>The multipart field that carries the file.</summary>
    public const string FileField = "file";

    [LoggerMessage(EventId = 1801, Level = LogLevel.Warning,
        Message = "An attachment file was published as {StoredName} but its record was not confirmed; the file is kept as a possible orphan.")]
    private static partial void LogPossibleOrphan(ILogger logger, string storedName, Exception exception);

    [LoggerMessage(EventId = 1802, Level = LogLevel.Error, Message = "The stored file of attachment {AttachmentId} is missing.")]
    private static partial void LogFileMissing(ILogger logger, Guid attachmentId);

    /// <summary>The order's active attachments (metadata only), oldest first.</summary>
    [HttpGet]
    [RequirePermission(Permissions.AttachmentsView)]
    public async Task<ActionResult<IReadOnlyList<AttachmentResponse>>> List(Guid orderId, CancellationToken cancellationToken)
    {
        var result = await attachments.ListAsync(orderId, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Uploads one file (multipart field <c>file</c>). The extension must be JPG/JPEG, PNG, PDF, STL, PLY
    /// or OBJ (415 <c>attachment_type_not_allowed</c>) and the content must match it (400
    /// <c>attachment_content_invalid</c>); larger than <c>Attachments:MaxFileSizeBytes</c> is 413
    /// <c>payload_too_large</c>, enforced while streaming. 409 <c>order_not_editable</c> for a cancelled
    /// order; 503 when no data root is configured.
    /// </summary>
    [HttpPost]
    [RequirePermission(Permissions.AttachmentsManage)]
    [DisableFormValueModelBinding]
    public async Task<ActionResult<AttachmentResponse>> Upload(Guid orderId, CancellationToken cancellationToken)
    {
        if (!store.IsConfigured)
        {
            return Problem(StatusCodes.Status503ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        }

        // The server's request-body limit for this request only (Kestrel and IIS in-process); the file
        // limit itself is enforced below while streaming. IIS request filtering must allow at least
        // this much (web.config maxAllowedContentLength).
        var bodyLimit = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false })
        {
            bodyLimit.MaxRequestBodySize = options.MaxRequestBytes;
        }

        if (Request.ContentLength > options.MaxRequestBytes)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, ErrorCodes.PayloadTooLarge);
        }

        var allowed = await attachments.CheckCanAddAsync(orderId, cancellationToken);
        if (!allowed.Succeeded)
        {
            return AdministrationResults.Problem(this, problemDetailsFactory, allowed.Error!);
        }

        if (!MediaTypeHeaderValue.TryParse(Request.ContentType, out var mediaType)
            || !string.Equals(mediaType.MediaType.Value, "multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value is not { Length: > 0 and <= 70 } boundary)
        {
            return Problem(StatusCodes.Status415UnsupportedMediaType, ErrorCodes.UnsupportedMediaType);
        }

        StagedAttachment? staged = null;
        try
        {
            var reader = new MultipartReader(boundary, Request.Body)
            {
                HeadersCountLimit = 8,
                HeadersLengthLimit = 8 * 1024,
                BodyLengthLimit = options.MaxRequestBytes,
            };
            string? fileName = null;
            while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
            {
                if (staged is not null
                    || !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                    || !disposition.IsFileDisposition()
                    || !string.Equals(HeaderUtilities.RemoveQuotes(disposition.Name).Value, FileField, StringComparison.Ordinal))
                {
                    return Invalid("Send exactly one file in the multipart field 'file'.");
                }

                fileName = AttachmentFileNames.Clean(disposition.FileNameStar.Value ?? HeaderUtilities.RemoveQuotes(disposition.FileName).Value);
                if (fileName is null)
                {
                    return Invalid("The file needs a name.");
                }

                if (AttachmentFormats.FromFileName(fileName) is not { } format)
                {
                    return Problem(StatusCodes.Status415UnsupportedMediaType, ErrorCodes.AttachmentTypeNotAllowed);
                }

                var (result, failure) = await store.StageAsync(section.Body, format, cancellationToken);
                switch (failure)
                {
                    case StageFailure.TooLarge:
                        return Problem(StatusCodes.Status413PayloadTooLarge, ErrorCodes.PayloadTooLarge);
                    case StageFailure.ContentInvalid:
                        return Problem(StatusCodes.Status400BadRequest, ErrorCodes.AttachmentContentInvalid);
                }

                staged = result;
            }

            if (staged is null || fileName is null)
            {
                return Invalid("A file is required.");
            }

            var access = CurrentUserAccess.Get(HttpContext) ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");
            try
            {
                var added = await attachments.AddAsync(orderId, staged, fileName, access.UserId, cancellationToken);
                return added.Succeeded
                    ? StatusCode(StatusCodes.Status201Created, added.Value)
                    : AdministrationResults.Problem(this, problemDetailsFactory, added.Error!);
            }
            catch (Exception exception) when (staged.Published)
            {
                // The commit failed or its outcome is unknown: the file may be referenced, so it is kept.
                LogPossibleOrphan(logger, staged.StoredName, exception);
                throw;
            }
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, ErrorCodes.PayloadTooLarge);
        }
        catch (InvalidDataException)
        {
            // Malformed multipart content (or limits of its structure exceeded).
            return Invalid("The upload is not valid multipart content.");
        }
        finally
        {
            if (staged is not null)
            {
                AttachmentStore.DiscardTemporary(staged);
            }
        }
    }

    /// <summary>
    /// Downloads an attachment of the order as <c>attachment</c> (never inline), with its validated
    /// Content-Type. 404 when it isn't an active attachment of this order.
    /// </summary>
    [HttpGet("{attachmentId:guid}/download")]
    [RequirePermission(Permissions.AttachmentsView)]
    public async Task<IActionResult> Download(Guid orderId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (!store.IsConfigured)
        {
            return Problem(StatusCodes.Status503ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        }

        var result = await attachments.OpenAsync(orderId, attachmentId, store, cancellationToken);
        if (!result.Succeeded)
        {
            if (result.Error!.Code == AttachmentErrorCodes.FileMissing)
            {
                LogFileMissing(logger, attachmentId);
            }

            return AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
        }

        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";

        // File(...) with a download name sets "Content-Disposition: attachment" with an encoded filename*.
        return File(result.Value!.Content, result.Value.ContentType, result.Value.FileName);
    }

    /// <summary>Removes an attachment logically (the file is kept). 409 <c>order_not_editable</c> for a cancelled order.</summary>
    [HttpDelete("{attachmentId:guid}")]
    [RequirePermission(Permissions.AttachmentsManage)]
    public async Task<IActionResult> Remove(Guid orderId, Guid attachmentId, CancellationToken cancellationToken)
    {
        var access = CurrentUserAccess.Get(HttpContext) ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");
        var result = await attachments.RemoveAsync(orderId, attachmentId, access.UserId, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    private ObjectResult Invalid(string message) =>
        AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(
            AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, FileField, message));

    private ObjectResult Problem(int status, string code)
    {
        var problem = problemDetailsFactory.CreateProblemDetails(HttpContext, status);
        problem.Title ??= ReasonPhrases.GetReasonPhrase(status);
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }
}

/// <summary>
/// Keeps MVC model binding from reading (and buffering) a multipart body as a form, so the action can
/// stream it itself with its own limits.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class DisableFormValueModelBindingAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.ValueProviderFactories.RemoveType<FormValueProviderFactory>();
        context.ValueProviderFactories.RemoveType<FormFileValueProviderFactory>();
        context.ValueProviderFactories.RemoveType<JQueryFormValueProviderFactory>();
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}

public static class OrderAttachmentsConfiguration
{
    /// <summary>Configuration key of the per-file limit in bytes (default 100 MiB).</summary>
    public const string MaxFileSizeKey = "Attachments:MaxFileSizeBytes";

    /// <summary>The highest accepted per-file limit (2 GiB), so the IIS limit (a 32-bit value) can always cover it.</summary>
    public const long MaxConfigurableFileSizeBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Registers the attachment store under <c>{DataRoot}/files/attachments</c> and the attachment service.</summary>
    public static IServiceCollection AddDentalLabOrderAttachments(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var maxFileSize = configuration.GetValue(MaxFileSizeKey, AttachmentOptions.DefaultMaxFileSizeBytes);
        if (maxFileSize is <= 0 or > MaxConfigurableFileSizeBytes)
        {
            throw new InvalidOperationException($"'{MaxFileSizeKey}' must be between 1 and {MaxConfigurableFileSizeBytes} bytes.");
        }

        services.AddSingleton(new AttachmentOptions(maxFileSize));
        services.AddSingleton<AttachmentStore>();
        services.AddScoped<OrderAttachmentService>();
        return services;
    }
}
