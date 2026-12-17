using DentalLab.Api.ErrorHandling;
using DentalLab.Api.Identity;
using DentalLab.Api.Orders;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Application.Orders;
using DentalLab.Application.Quotations;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Quotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Quotations;

/// <summary>
/// Quotations (T20). Reading needs <c>Quotations.View</c>; amounts appear only with <c>Prices.View</c>.
/// Creating and editing drafts need <c>Quotations.Manage</c> (lines and creation also <c>Prices.View</c>;
/// creating from an order also <c>Orders.View</c>). Issuing needs <c>Quotations.Issue</c> and
/// <c>Prices.View</c> plus an <c>Idempotency-Key</c> header (a UUID); cancelling needs
/// <c>Quotations.Cancel</c>. Manual unit prices need <c>Prices.Override</c>. Quotations are never deleted.
/// Conversion into an order and the PDF download: T21.
/// </summary>
[ApiController]
[Route("api/quotations")]
public sealed class QuotationsController(QuotationService quotations, DocumentPdfStore pdfStore, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>The <c>Retry-After</c> (seconds) of a 503 <c>document_pdf_unavailable</c>.</summary>
    public const string PdfRetryAfterSeconds = "30";

    /// <summary>
    /// Quotations, newest first, filtered server-side (<c>search</c>, <c>customerId</c>, <c>status</c>,
    /// <c>currency</c>, inclusive <c>issueDateFrom</c>/<c>issueDateTo</c>) and paged.
    /// </summary>
    [HttpGet]
    [RequirePermission(Permissions.QuotationsView)]
    public async Task<ActionResult<PagedResult<QuotationSummaryResponse>>> List([FromQuery] PageRequest paging, [FromQuery] QuotationListFilter filter, CancellationToken cancellationToken) =>
        Ok(await quotations.ListAsync(paging, filter, Caller().CanSeePrices, cancellationToken));

    /// <summary>
    /// Quotation-editor price preview (T22): what new lines of the products would be priced at now for the
    /// customer in the currency (customer price → standard price → missing), with the same query and
    /// answer as <c>GET /api/orders/price-preview</c>. Needs <c>Quotations.Manage</c> and <c>Prices.View</c>
    /// (no order permission). Read-only; saving the draft resolves the prices again.
    /// </summary>
    [HttpGet("price-preview")]
    [RequirePermission(Permissions.QuotationsManage)]
    public async Task<ActionResult<IReadOnlyList<OrderPricePreviewItem>>> PricePreview([FromQuery] OrderPricePreviewQuery query, CancellationToken cancellationToken) =>
        Caller().CanSeePrices ? Ok(await quotations.PreviewPricesAsync(query, cancellationToken)) : ForbiddenProblem();

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.QuotationsView)]
    public async Task<ActionResult<QuotationResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await quotations.GetAsync(id, Caller().CanSeePrices, cancellationToken));

    /// <summary>Creates a direct draft quotation, priced by the server.</summary>
    [HttpPost]
    [RequirePermission(Permissions.QuotationsManage)]
    public async Task<ActionResult<QuotationResponse>> Create(CreateQuotationRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices ? Created(await quotations.CreateAsync(request, caller, cancellationToken)) : ForbiddenProblem();
    }

    /// <summary>Creates a draft quotation from an existing order, copying its lines and price snapshots.</summary>
    [HttpPost("from-order")]
    [RequirePermission(Permissions.QuotationsManage)]
    public async Task<ActionResult<QuotationResponse>> CreateFromOrder(CreateQuotationFromOrderRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices && CurrentAccess().HasPermission(Permissions.OrdersView)
            ? Created(await quotations.CreateFromOrderAsync(request, caller, cancellationToken))
            : ForbiddenProblem();
    }

    /// <summary>Replaces the details of a draft (dentist, patient reference, validity, notes).</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.QuotationsManage)]
    public async Task<ActionResult<QuotationResponse>> Update(Guid id, UpdateQuotationRequest request, CancellationToken cancellationToken) =>
        Result(await quotations.UpdateAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>Replaces the lines of a draft; existing lines keep their price snapshot, new lines are priced now.</summary>
    [HttpPut("{id:guid}/items")]
    [RequirePermission(Permissions.QuotationsManage)]
    public async Task<ActionResult<QuotationResponse>> ReplaceItems(Guid id, ReplaceQuotationItemsRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices ? Result(await quotations.ReplaceItemsAsync(id, request, caller, cancellationToken)) : ForbiddenProblem();
    }

    /// <summary>
    /// Issues a draft: number <c>QUO-YYYY-NNNNN</c>, issue date, PDF snapshot and audit in one transaction.
    /// A retry with the same <c>Idempotency-Key</c> returns the issued quotation; the key with another
    /// request is 409 <c>idempotency_key_reused</c>.
    /// </summary>
    [HttpPost("{id:guid}/issue")]
    [RequirePermission(Permissions.QuotationsIssue)]
    public async Task<ActionResult<QuotationResponse>> Issue(
        Guid id, [FromHeader(Name = OrdersController.IdempotencyKeyHeader)] string? idempotencyKey, IssueQuotationRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        if (!caller.CanSeePrices)
        {
            return ForbiddenProblem();
        }

        if (!Guid.TryParse(idempotencyKey, out var key) || key == Guid.Empty)
        {
            return AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(
                AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, OrdersController.IdempotencyKeyHeader, "A UUID Idempotency-Key header is required."));
        }

        return Result(await quotations.IssueAsync(id, key, request, caller, cancellationToken));
    }

    /// <summary>
    /// Converts an issued direct quotation into a new <c>Pending</c> order with the quotation's price
    /// snapshots (T21, D011), once. Needs <c>Orders.Create</c> (it creates an order), <c>Quotations.View</c>
    /// and <c>Prices.View</c>, plus an <c>Idempotency-Key</c> header (a UUID). Returns the order (201); a
    /// retry with the same key returns the same order (201); the key with another request is 409
    /// <c>idempotency_key_reused</c>.
    /// </summary>
    [HttpPost("{id:guid}/convert-to-order")]
    [RequirePermission(Permissions.OrdersCreate)]
    public async Task<ActionResult<OrderResponse>> ConvertToOrder(
        Guid id, [FromHeader(Name = OrdersController.IdempotencyKeyHeader)] string? idempotencyKey, ConvertQuotationRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        if (!caller.CanSeePrices || !CurrentAccess().HasPermission(Permissions.QuotationsView))
        {
            return ForbiddenProblem();
        }

        if (!Guid.TryParse(idempotencyKey, out var key) || key == Guid.Empty)
        {
            return AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(
                AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, OrdersController.IdempotencyKeyHeader, "A UUID Idempotency-Key header is required."));
        }

        var result = await quotations.ConvertToOrderAsync(id, key, request, caller, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(OrdersController.Get), "Orders", new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Downloads the original PDF of an issued (also later cancelled) quotation. Needs <c>Quotations.View</c>
    /// and <c>Prices.View</c> (the PDF shows amounts). A PDF not generated yet is generated on demand; when
    /// that isn't possible now the answer is 503 <c>document_pdf_unavailable</c> with <c>Retry-After</c>.
    /// Never cached, never sniffed, always an attachment.
    /// </summary>
    [HttpGet("{id:guid}/pdf")]
    [RequirePermission(Permissions.QuotationsView)]
    public async Task<IActionResult> Pdf(Guid id, CancellationToken cancellationToken)
    {
        if (!Caller().CanSeePrices)
        {
            return ForbiddenProblem();
        }

        if (!pdfStore.IsConfigured)
        {
            return StatusProblem(StatusCodes.Status503ServiceUnavailable, ErrorCodes.ServiceUnavailable);
        }

        var result = await quotations.OpenPdfAsync(id, cancellationToken);
        if (!result.Succeeded)
        {
            if (result.Error!.Code == QuotationErrorCodes.PdfUnavailable)
            {
                Response.Headers.RetryAfter = PdfRetryAfterSeconds;
                return StatusProblem(StatusCodes.Status503ServiceUnavailable, QuotationErrorCodes.PdfUnavailable);
            }

            return AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
        }

        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";

        // File(...) with a download name sets "Content-Disposition: attachment" (server-controlled name from the number).
        return File(result.Value!.Content, "application/pdf", result.Value.FileName);
    }

    /// <summary>Cancels a draft or issued quotation with a reason; the number and the original PDF are kept.</summary>
    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(Permissions.QuotationsCancel)]
    public async Task<ActionResult<QuotationResponse>> Cancel(Guid id, QuotationReasonRequest request, CancellationToken cancellationToken) =>
        Result(await quotations.CancelAsync(id, request, Caller().CanSeePrices, cancellationToken));

    private UserAccess CurrentAccess() =>
        CurrentUserAccess.Get(HttpContext) ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");

    /// <summary>The caller's current permissions (read from the database on this request).</summary>
    private QuotationCaller Caller()
    {
        var access = CurrentAccess();
        return new QuotationCaller(access.UserId, access.HasPermission(Permissions.PricesView), access.HasPermission(Permissions.PricesOverride));
    }

    private ObjectResult StatusProblem(int status, string code)
    {
        var problem = problemDetailsFactory.CreateProblemDetails(HttpContext, status);
        problem.Title ??= ReasonPhrases.GetReasonPhrase(status);
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }

    private ObjectResult ForbiddenProblem() =>
        AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(AdministrationFailure.Forbidden, "forbidden"));

    private ActionResult<QuotationResponse> Created(AdministrationResult<QuotationResponse> result) =>
        result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

public static class QuotationsConfiguration
{
    public static IServiceCollection AddDentalLabQuotations(this IServiceCollection services)
    {
        services.AddScoped<QuotationService>();
        return services;
    }
}
