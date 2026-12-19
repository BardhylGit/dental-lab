using DentalLab.Api.ErrorHandling;
using DentalLab.Api.Identity;
using DentalLab.Api.Orders;
using DentalLab.Application.Billing;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Billing;
using DentalLab.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Billing;

/// <summary>
/// Payments and what customers owe (T26, D016). Reading payments needs <c>Payments.View</c>; amounts
/// appear only with <c>Prices.View</c> (omitted otherwise, never zero). The outstanding-invoice list and
/// customer balances consist of amounts, so they need <c>Payments.View</c> and <c>Prices.View</c>.
/// Recording needs <c>Payments.Manage</c>, <c>Prices.View</c> and an <c>Idempotency-Key</c> header (a
/// UUID). Reversing needs <c>Payments.Reverse</c> only (the response carries amounts only with
/// <c>Prices.View</c>). Payments are never edited or deleted.
/// </summary>
[ApiController]
[Route("api/payments")]
public sealed class PaymentsController(PaymentService payments, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>
    /// Payments, newest payment date first, filtered server-side (<c>customerId</c>, <c>currency</c>, <c>status</c>,
    /// <c>method</c>, <c>invoiceId</c>, inclusive <c>paymentDateFrom</c>/<c>paymentDateTo</c>) and paged.
    /// </summary>
    [HttpGet]
    [RequirePermission(Permissions.PaymentsView)]
    public async Task<ActionResult<PagedResult<PaymentSummaryResponse>>> List([FromQuery] PageRequest paging, [FromQuery] PaymentListFilter filter, CancellationToken cancellationToken) =>
        Ok(await payments.ListAsync(paging, filter, Caller().CanSeePrices, cancellationToken));

    /// <summary>
    /// Issued invoices with something still owed (<c>customerId</c>, <c>currency</c>, <c>search</c> on the number),
    /// oldest issue date first, paged, with total, paid, outstanding and the derived payment status.
    /// </summary>
    [HttpGet("outstanding-invoices")]
    [RequirePermission(Permissions.PaymentsView)]
    public async Task<ActionResult<PagedResult<OutstandingInvoiceResponse>>> OutstandingInvoices(
        [FromQuery] PageRequest paging, [FromQuery] OutstandingInvoiceFilter filter, CancellationToken cancellationToken) =>
        Caller().CanSeePrices ? Ok(await payments.ListOutstandingInvoicesAsync(paging, filter, cancellationToken)) : ForbiddenProblem();

    /// <summary>A customer's invoiced, paid and outstanding amounts per currency (never totalled across currencies).</summary>
    [HttpGet("balances")]
    [RequirePermission(Permissions.PaymentsView)]
    public async Task<ActionResult<CustomerBalanceResponse>> Balances([FromQuery] CustomerBalanceQuery query, CancellationToken cancellationToken) =>
        Caller().CanSeePrices ? Result(await payments.GetBalanceAsync(query.CustomerId, cancellationToken)) : ForbiddenProblem();

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.PaymentsView)]
    public async Task<ActionResult<PaymentResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await payments.GetAsync(id, Caller().CanSeePrices, cancellationToken));

    /// <summary>
    /// Records a payment allocated in full to issued invoices of one customer and currency, atomically. A
    /// retry with the same <c>Idempotency-Key</c> returns the payment recorded first (201); the key with a
    /// different request is 409 <c>idempotency_key_reused</c>.
    /// </summary>
    [HttpPost]
    [RequirePermission(Permissions.PaymentsManage)]
    public async Task<ActionResult<PaymentResponse>> Record(
        [FromHeader(Name = OrdersController.IdempotencyKeyHeader)] string? idempotencyKey, RecordPaymentRequest request, CancellationToken cancellationToken)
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

        var result = await payments.RecordAsync(key, request, caller, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Reverses an active payment with a reason: its allocations stop counting and the invoices owe the
    /// amounts again. Nothing is deleted. No idempotency key: the version and the terminal status make a
    /// repeat a 409.
    /// </summary>
    [HttpPost("{id:guid}/reverse")]
    [RequirePermission(Permissions.PaymentsReverse)]
    public async Task<ActionResult<PaymentResponse>> Reverse(Guid id, ReversePaymentRequest request, CancellationToken cancellationToken) =>
        Result(await payments.ReverseAsync(id, request, Caller(), cancellationToken));

    /// <summary>The caller's current permissions (read from the database on this request).</summary>
    private PaymentCaller Caller()
    {
        var access = CurrentUserAccess.Get(HttpContext) ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");
        return new PaymentCaller(access.UserId, access.HasPermission(Permissions.PricesView));
    }

    private ObjectResult ForbiddenProblem() =>
        AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(AdministrationFailure.Forbidden, "forbidden"));

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}
