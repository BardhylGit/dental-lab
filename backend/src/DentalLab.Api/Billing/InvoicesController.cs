using DentalLab.Api.ErrorHandling;
using DentalLab.Api.Identity;
using DentalLab.Api.Orders;
using DentalLab.Api.Quotations;
using DentalLab.Application.Billing;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Application.Orders;
using DentalLab.Infrastructure.Billing;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.WebUtilities;

namespace DentalLab.Api.Billing;

/// <summary>
/// Invoices (T23). Reading needs <c>Invoices.View</c>; amounts appear only with <c>Prices.View</c>.
/// Creating, editing and issuing drafts need <c>Invoices.Create</c> and <c>Prices.View</c> (a financial
/// document; only the details edit works without it); selecting orders (creation from orders, replacing
/// the orders, the eligible-order list) also needs <c>Orders.View</c>. Issuing needs an
/// <c>Idempotency-Key</c> header (a UUID). Manual unit prices on direct lines need <c>Prices.Override</c>.
/// Invoices are never deleted. Cancelling (T24) needs <c>Invoices.Cancel</c>; the PDF download (T24)
/// needs <c>Invoices.View</c> and <c>Prices.View</c>.
/// </summary>
[ApiController]
[Route("api/invoices")]
public sealed class InvoicesController(InvoiceService invoices, DocumentPdfStore pdfStore, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>
    /// Invoices, newest first, filtered server-side (<c>search</c> on number or customer name, <c>customerId</c>,
    /// <c>status</c>, <c>currency</c>, <c>kind</c>, <c>orderId</c>, inclusive <c>issueDateFrom</c>/<c>issueDateTo</c>) and paged.
    /// </summary>
    [HttpGet]
    [RequirePermission(Permissions.InvoicesView)]
    public async Task<ActionResult<PagedResult<InvoiceSummaryResponse>>> List([FromQuery] PageRequest paging, [FromQuery] InvoiceListFilter filter, CancellationToken cancellationToken) =>
        Ok(await invoices.ListAsync(paging, filter, Caller().CanSeePrices, cancellationToken, CurrentAccess().HasPermission(Permissions.PaymentsView)));

    /// <summary>
    /// Direct-invoice price preview (T25): the same query, validation and answer as
    /// <c>GET /api/orders/price-preview</c>. Needs <c>Invoices.Create</c> and <c>Prices.View</c> (no order or
    /// quotation permission). Read-only; saving the draft resolves the prices again.
    /// </summary>
    [HttpGet("price-preview")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<IReadOnlyList<OrderPricePreviewItem>>> PricePreview([FromQuery] OrderPricePreviewQuery query, CancellationToken cancellationToken) =>
        Caller().CanSeePrices ? Ok(await invoices.PreviewPricesAsync(query, cancellationToken)) : ForbiddenProblem();

    /// <summary>
    /// Orders that can be invoiced now (<c>Ready</c>/<c>Delivered</c>, not on an active issued invoice),
    /// filtered by <c>customerId</c>, <c>currency</c> and <c>search</c> (order number), oldest first, paged.
    /// Needs <c>Invoices.Create</c> and <c>Orders.View</c>; totals only with <c>Prices.View</c>. Advisory:
    /// issuance checks the orders again.
    /// </summary>
    [HttpGet("eligible-orders")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<PagedResult<EligibleOrderResponse>>> EligibleOrders([FromQuery] PageRequest paging, [FromQuery] EligibleOrderFilter filter, CancellationToken cancellationToken) =>
        CurrentAccess().HasPermission(Permissions.OrdersView)
            ? Ok(await invoices.ListEligibleOrdersAsync(paging, filter, Caller().CanSeePrices, cancellationToken))
            : ForbiddenProblem();

    /// <summary>The invoice; an issued invoice carries its derived payment state (T26) for callers with <c>Payments.View</c> (amounts also need <c>Prices.View</c>).</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.InvoicesView)]
    public async Task<ActionResult<InvoiceResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await invoices.GetAsync(id, Caller().CanSeePrices, cancellationToken, CurrentAccess().HasPermission(Permissions.PaymentsView)));

    /// <summary>Creates a direct draft invoice (no order), priced by the server.</summary>
    [HttpPost]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> Create(CreateInvoiceRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices ? Created(await invoices.CreateAsync(request, caller, cancellationToken)) : ForbiddenProblem();
    }

    /// <summary>Creates a draft invoice of whole orders (one: individual; several: consolidated), copying their snapshots.</summary>
    [HttpPost("from-orders")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> CreateFromOrders(CreateInvoiceFromOrdersRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices && CurrentAccess().HasPermission(Permissions.OrdersView)
            ? Created(await invoices.CreateFromOrdersAsync(request, caller, cancellationToken))
            : ForbiddenProblem();
    }

    /// <summary>Replaces the details of a draft (notes; dentist and patient reference on direct invoices).</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> Update(Guid id, UpdateInvoiceRequest request, CancellationToken cancellationToken) =>
        Result(await invoices.UpdateAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>Replaces the lines of a direct draft; existing lines keep their price snapshot, new lines are priced now.</summary>
    [HttpPut("{id:guid}/items")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> ReplaceItems(Guid id, ReplaceInvoiceItemsRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices ? Result(await invoices.ReplaceItemsAsync(id, request, caller, cancellationToken)) : ForbiddenProblem();
    }

    /// <summary>Replaces the orders of an order draft; every listed order is copied again from its current state.</summary>
    [HttpPut("{id:guid}/orders")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> ReplaceOrders(Guid id, ReplaceInvoiceOrdersRequest request, CancellationToken cancellationToken)
    {
        var caller = Caller();
        return caller.CanSeePrices && CurrentAccess().HasPermission(Permissions.OrdersView)
            ? Result(await invoices.ReplaceOrdersAsync(id, request, caller, cancellationToken))
            : ForbiddenProblem();
    }

    /// <summary>
    /// Issues a draft: order revalidation and links, number <c>INV-YYYY-NNNNN</c>, issue date, PDF snapshot
    /// and audit in one transaction. A retry with the same <c>Idempotency-Key</c> returns the issued
    /// invoice; the key with another request is 409 <c>idempotency_key_reused</c>.
    /// </summary>
    [HttpPost("{id:guid}/issue")]
    [RequirePermission(Permissions.InvoicesCreate)]
    public async Task<ActionResult<InvoiceResponse>> Issue(
        Guid id, [FromHeader(Name = OrdersController.IdempotencyKeyHeader)] string? idempotencyKey, IssueInvoiceRequest request, CancellationToken cancellationToken)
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

        return Result(await invoices.IssueAsync(id, key, request, caller, cancellationToken));
    }

    /// <summary>
    /// Cancels a draft or issued invoice with a reason (T24, D013). Needs <c>Invoices.Cancel</c> only; the
    /// response carries amounts only with <c>Prices.View</c>. Number, values and the original PDF stay; an
    /// issued invoice's orders are released for a new invoice. No idempotency key: the version and the
    /// terminal status make a repeat a 409. An invoice with active payment allocations is refused with 409
    /// <c>invoice_has_active_payments</c> (T26): reverse the payments first.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(Permissions.InvoicesCancel)]
    public async Task<ActionResult<InvoiceResponse>> Cancel(Guid id, CancelInvoiceRequest request, CancellationToken cancellationToken) =>
        Result(await invoices.CancelAsync(id, request, Caller().CanSeePrices, cancellationToken));

    /// <summary>
    /// Downloads the original PDF of an issued (also later cancelled) invoice (T24). Needs <c>Invoices.View</c>
    /// and <c>Prices.View</c> (the PDF shows amounts). A PDF not generated yet is generated on demand; when
    /// that isn't possible now the answer is 503 <c>document_pdf_unavailable</c> with <c>Retry-After</c>.
    /// Never cached, never sniffed, always an attachment.
    /// </summary>
    [HttpGet("{id:guid}/pdf")]
    [RequirePermission(Permissions.InvoicesView)]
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

        var result = await invoices.OpenPdfAsync(id, cancellationToken);
        if (!result.Succeeded)
        {
            if (result.Error!.Code == InvoiceErrorCodes.PdfUnavailable)
            {
                Response.Headers.RetryAfter = QuotationsController.PdfRetryAfterSeconds;
                return StatusProblem(StatusCodes.Status503ServiceUnavailable, InvoiceErrorCodes.PdfUnavailable);
            }

            return AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
        }

        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";

        // File(...) with a download name sets "Content-Disposition: attachment" (server-controlled name from the number).
        return File(result.Value!.Content, "application/pdf", result.Value.FileName);
    }

    private ObjectResult StatusProblem(int status, string code)
    {
        var problem = problemDetailsFactory.CreateProblemDetails(HttpContext, status);
        problem.Title ??= ReasonPhrases.GetReasonPhrase(status);
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }

    private UserAccess CurrentAccess() =>
        CurrentUserAccess.Get(HttpContext) ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");

    /// <summary>The caller's current permissions (read from the database on this request).</summary>
    private InvoiceCaller Caller()
    {
        var access = CurrentAccess();
        return new InvoiceCaller(access.UserId, access.HasPermission(Permissions.PricesView), access.HasPermission(Permissions.PricesOverride));
    }

    private ObjectResult ForbiddenProblem() =>
        AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(AdministrationFailure.Forbidden, "forbidden"));

    private ActionResult<InvoiceResponse> Created(AdministrationResult<InvoiceResponse> result) =>
        result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

public static class BillingConfiguration
{
    public static IServiceCollection AddDentalLabBilling(this IServiceCollection services)
    {
        services.AddScoped<InvoiceOrderLinks>();
        services.AddScoped<PaymentService>();
        services.AddScoped<InvoiceService>();
        return services;
    }
}
