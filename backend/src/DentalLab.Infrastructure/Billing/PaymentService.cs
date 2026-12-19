using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Application.Billing;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Domain.Billing;
using DentalLab.Domain.Common;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Infrastructure.Billing;

/// <summary>
/// Payments (T26, D016): idempotent recording of a payment allocated in full to issued invoices of one
/// customer and currency, reversal with a reason, and the derived invoice payment state (paid,
/// outstanding, status) computed from active allocations only. No balance is stored anywhere.
/// </summary>
/// <remarks>
/// <para>Lock order (shared with invoice issuance and cancellation, which start with their invoice row):
/// the invoice rows by id (<c>FOR UPDATE</c>), then the payment row. Recording locks every allocated invoice
/// before reading what is owed, so concurrent payments on one invoice are serialized and the second sees
/// the first; a cancellation waiting for the invoice row sees the committed allocations (and the reverse).
/// Nothing here locks orders, customers or other payments.</para>
/// <para>Database guarantees independent of the service: one customer and currency per payment and its
/// invoices (composite foreign keys), an active allocation only on an issued invoice (status copies kept by
/// cascading foreign keys plus a check, so cancelling an invoice with active allocations fails), active
/// allocations never above the invoice total (insert trigger that locks the invoice row), and payments
/// and allocations are never deleted or changed except by a reversal (triggers).</para>
/// </remarks>
public sealed class PaymentService(DentalLabDbContext db, AuditLog audit, TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions FingerprintJson = new(JsonSerializerDefaults.Web);

    // ---- Reading ----------------------------------------------------------------------------------

    /// <summary>Payments, newest payment date first, filtered server-side and paged; amounts only with <paramref name="includePrices"/>.</summary>
    public async Task<PagedResult<PaymentSummaryResponse>> ListAsync(PageRequest paging, PaymentListFilter filter, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Payment>().AsNoTracking();
        if (filter.CustomerId is { } customerId)
        {
            query = query.Where(payment => payment.CustomerId == customerId);
        }

        if (filter.Currency is { } currency)
        {
            query = query.Where(payment => payment.Currency == currency);
        }

        if (filter.Status is { } status)
        {
            query = query.Where(payment => payment.Status == status);
        }

        if (filter.Method is { } method)
        {
            query = query.Where(payment => payment.Method == method);
        }

        if (filter.InvoiceId is { } invoiceId)
        {
            query = query.Where(payment => payment.Allocations.Any(allocation => allocation.InvoiceId == invoiceId));
        }

        if (filter.PaymentDateFrom is { } from)
        {
            query = query.Where(payment => payment.PaymentDate >= from);
        }

        if (filter.PaymentDateTo is { } to)
        {
            query = query.Where(payment => payment.PaymentDate <= to);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(payment => payment.PaymentDate)
            .ThenByDescending(payment => payment.CreatedAt)
            .ThenByDescending(payment => payment.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(payment => new
            {
                payment.Id,
                payment.CustomerId,
                CustomerName = payment.Customer!.Name,
                payment.Currency,
                payment.Amount,
                payment.Method,
                payment.PaymentDate,
                payment.Reference,
                payment.Status,
                InvoiceNumbers = payment.Allocations.Select(allocation => allocation.Invoice!.Number!).ToList(),
                payment.CreatedAt,
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(row => new PaymentSummaryResponse(
            row.Id,
            new InvoicePartyReference(row.CustomerId, row.CustomerName),
            row.Currency,
            includePrices ? Currencies.AtScale(row.Currency, row.Amount) : null,
            row.Method,
            row.PaymentDate,
            row.Reference,
            row.Status,
            [.. row.InvoiceNumbers.Order(StringComparer.Ordinal)],
            row.CreatedAt))
            .ToList();

        return new PagedResult<PaymentSummaryResponse>(items, paging.Page, paging.PageSize, total);
    }

    public async Task<AdministrationResult<PaymentResponse>> GetAsync(Guid id, bool includePrices, CancellationToken cancellationToken)
    {
        var payment = await db.Set<Payment>().AsNoTracking()
            .Include(row => row.Customer)
            .Include(row => row.Allocations).ThenInclude(allocation => allocation.Invoice)
            .AsSplitQuery()
            .SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        return payment is null ? AdministrationResult.NotFound<PaymentResponse>() : AdministrationResult.Ok(ToResponse(payment, includePrices));
    }

    /// <summary>
    /// Issued invoices with something still owed, oldest issue date first, filtered and paged (the invoices a
    /// payment can be allocated to). Advisory: recording checks everything again under the invoice locks.
    /// </summary>
    public async Task<PagedResult<OutstandingInvoiceResponse>> ListOutstandingInvoicesAsync(PageRequest paging, OutstandingInvoiceFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var invoices = db.Set<Invoice>().AsNoTracking().Where(invoice => invoice.Status == InvoiceStatuses.Issued);
        if (filter.CustomerId is { } customerId)
        {
            invoices = invoices.Where(invoice => invoice.CustomerId == customerId);
        }

        if (filter.Currency is { } currency)
        {
            invoices = invoices.Where(invoice => invoice.Currency == currency);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + CatalogService.EscapeLike(filter.Search.Trim()) + "%";
            invoices = invoices.Where(invoice => EF.Functions.ILike(invoice.Number!, pattern, @"\"));
        }

        var query = invoices
            .Select(invoice => new
            {
                invoice.Id,
                Number = invoice.Number!,
                invoice.CustomerId,
                CustomerName = invoice.Customer!.Name,
                invoice.Currency,
                IssueDate = invoice.IssueDate!.Value,
                invoice.Total,
                Paid = db.Set<PaymentAllocation>()
                    .Where(allocation => allocation.InvoiceId == invoice.Id && allocation.PaymentStatus == PaymentStatuses.Active)
                    .Sum(allocation => (decimal?)allocation.Amount) ?? 0m,
            })
            .Where(row => row.Paid < row.Total);

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(row => row.IssueDate)
            .ThenBy(row => row.Number)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .ToListAsync(cancellationToken);

        var items = rows.Select(row => new OutstandingInvoiceResponse(
            row.Id,
            row.Number,
            new InvoicePartyReference(row.CustomerId, row.CustomerName),
            row.Currency,
            row.IssueDate,
            Currencies.AtScale(row.Currency, row.Total),
            Currencies.AtScale(row.Currency, row.Paid),
            Currencies.AtScale(row.Currency, PaymentRules.Outstanding(row.Total, row.Paid)),
            PaymentRules.StatusOf(row.Total, row.Paid)))
            .ToList();

        return new PagedResult<OutstandingInvoiceResponse>(items, paging.Page, paging.PageSize, total);
    }

    /// <summary>
    /// The customer's balance per currency from issued invoices and their active allocations (never across
    /// currencies; drafts, cancelled invoices and reversed payments don't count).
    /// </summary>
    public async Task<AdministrationResult<CustomerBalanceResponse>> GetBalanceAsync(Guid customerId, CancellationToken cancellationToken)
    {
        if (!await db.Set<Customer>().AnyAsync(customer => customer.Id == customerId, cancellationToken))
        {
            return AdministrationResult.NotFound<CustomerBalanceResponse>();
        }

        var rows = await db.Set<Invoice>().AsNoTracking()
            .Where(invoice => invoice.CustomerId == customerId && invoice.Status == InvoiceStatuses.Issued)
            .Select(invoice => new
            {
                invoice.Currency,
                invoice.Total,
                Paid = db.Set<PaymentAllocation>()
                    .Where(allocation => allocation.InvoiceId == invoice.Id && allocation.PaymentStatus == PaymentStatuses.Active)
                    .Sum(allocation => (decimal?)allocation.Amount) ?? 0m,
            })
            .ToListAsync(cancellationToken);

        var balances = rows
            .GroupBy(row => row.Currency)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var invoiced = group.Sum(row => row.Total);
                var paid = group.Sum(row => row.Paid);
                return new CurrencyBalanceResponse(
                    group.Key,
                    Currencies.AtScale(group.Key, invoiced),
                    Currencies.AtScale(group.Key, paid),
                    Currencies.AtScale(group.Key, PaymentRules.Outstanding(invoiced, paid)),
                    group.Count(),
                    group.Count(row => row.Paid < row.Total));
            })
            .ToList();

        return AdministrationResult.Ok(new CustomerBalanceResponse(customerId, balances));
    }

    /// <summary>The derived payment state of these issued invoices (paid from active allocations), by invoice id.</summary>
    internal async Task<Dictionary<Guid, decimal>> PaidAmountsAsync(IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken)
    {
        var ids = invoiceIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        return await db.Set<PaymentAllocation>().AsNoTracking()
            .Where(allocation => ids.Contains(allocation.InvoiceId) && allocation.PaymentStatus == PaymentStatuses.Active)
            .GroupBy(allocation => allocation.InvoiceId)
            .Select(group => new { InvoiceId = group.Key, Paid = group.Sum(allocation => allocation.Amount) })
            .ToDictionaryAsync(row => row.InvoiceId, row => row.Paid, cancellationToken);
    }

    /// <summary>The payment state shown on an issued invoice; amounts only with <paramref name="includePrices"/>.</summary>
    internal static InvoicePaymentState State(string currency, decimal total, decimal paid, bool includePrices) => new(
        PaymentRules.StatusOf(total, paid),
        includePrices ? Currencies.AtScale(currency, paid) : null,
        includePrices ? Currencies.AtScale(currency, PaymentRules.Outstanding(total, paid)) : null);

    /// <summary>Whether the invoice has active allocations (the D013 cancellation guard; call under the invoice row lock).</summary>
    internal Task<bool> HasActiveAllocationsAsync(Guid invoiceId, CancellationToken cancellationToken) =>
        db.Set<PaymentAllocation>().AnyAsync(allocation => allocation.InvoiceId == invoiceId && allocation.PaymentStatus == PaymentStatuses.Active, cancellationToken);

    // ---- Recording --------------------------------------------------------------------------------

    /// <summary>
    /// Records a payment and its allocations atomically, idempotently for <paramref name="idempotencyKey"/>.
    /// In one transaction: the allocated invoices are locked by id; each must be issued, of the payment's
    /// customer and currency, and owe at least its allocation (total minus active allocations, read under
    /// the lock); then the payment, its allocations and the audit entry are written. Nothing is stored on
    /// the invoices: their payment state is derived.
    /// </summary>
    /// <returns>
    /// The payment (also for a retry of the same request by the same user); 400 (validation, unknown invoice,
    /// a future payment date); 409 <c>idempotency_key_reused</c>, <c>payment_invoice_not_payable</c>,
    /// <c>payment_invoices_mismatch</c>, <c>payment_exceeds_outstanding</c>.
    /// </returns>
    public async Task<AdministrationResult<PaymentResponse>> RecordAsync(Guid idempotencyKey, RecordPaymentRequest request, PaymentCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        var fingerprint = Fingerprint(request);
        if (await ReplayAsync(idempotencyKey, fingerprint, caller, cancellationToken) is { } replay)
        {
            return replay;
        }

        var paymentDate = request.PaymentDate!.Value;
        if (paymentDate > BusinessCalendar.Today(timeProvider))
        {
            return AdministrationResult.Invalid<PaymentResponse>("paymentDate", PaymentMessages.PaymentDate);
        }

        Guid paymentId;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var invoiceIds = request.Allocations.Select(allocation => allocation.InvoiceId).ToArray();
            var locked = (await LockInvoicesAsync(invoiceIds, cancellationToken)).ToHashSet();
            for (var index = 0; index < invoiceIds.Length; index++)
            {
                if (!locked.Contains(invoiceIds[index]))
                {
                    return AdministrationResult.Invalid<PaymentResponse>($"allocations[{index}].invoiceId", PaymentMessages.UnknownInvoice);
                }
            }

            // A concurrent request with this key may have committed while this one waited for the invoices.
            if (await db.Set<Payment>().AnyAsync(payment => payment.IdempotencyKey == idempotencyKey, cancellationToken))
            {
                await transaction.RollbackAsync(cancellationToken);
                return await ReplayAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                    ?? throw new InvalidOperationException("The idempotency key exists, but no payment with it was found.");
            }

            // Read under the locks: no allocation to these invoices and no status change can commit until this one does.
            var invoices = await db.Set<Invoice>().AsNoTracking()
                .Where(invoice => invoiceIds.Contains(invoice.Id))
                .Select(invoice => new { invoice.Id, invoice.Number, invoice.Status, invoice.CustomerId, invoice.Currency, invoice.Total })
                .ToDictionaryAsync(invoice => invoice.Id, cancellationToken);
            var paid = await PaidAmountsAsync(invoiceIds, cancellationToken);

            foreach (var invoice in invoices.Values)
            {
                if (!PaymentRules.AcceptsPayments(invoice.Status))
                {
                    return AdministrationResult.Conflict<PaymentResponse>(PaymentErrorCodes.InvoiceNotPayable);
                }

                if (invoice.CustomerId != request.CustomerId || invoice.Currency != request.Currency)
                {
                    return AdministrationResult.Conflict<PaymentResponse>(PaymentErrorCodes.InvoicesMismatch);
                }
            }

            foreach (var allocation in request.Allocations)
            {
                var invoice = invoices[allocation.InvoiceId];
                if (allocation.Amount > PaymentRules.Outstanding(invoice.Total, paid.GetValueOrDefault(invoice.Id)))
                {
                    return AdministrationResult.Conflict<PaymentResponse>(PaymentErrorCodes.ExceedsOutstanding);
                }
            }

            var payment = new Payment
            {
                Id = Guid.NewGuid(),
                CustomerId = request.CustomerId,
                Currency = request.Currency,
                Amount = request.Amount,
                Method = request.Method,
                PaymentDate = paymentDate,
                Reference = Clean(request.Reference),
                Notes = Clean(request.Notes),
                Status = PaymentStatuses.Active,
                CreatedAt = timeProvider.GetUtcNow().UtcDateTime,
                CreatedByUserId = caller.UserId,
                IdempotencyKey = idempotencyKey,
                RequestFingerprint = fingerprint,
            };
            payment.Allocations.AddRange(request.Allocations.Select(allocation => new PaymentAllocation
            {
                PaymentId = payment.Id,
                InvoiceId = allocation.InvoiceId,
                CustomerId = payment.CustomerId,
                Currency = payment.Currency,
                Amount = allocation.Amount,
                PaymentStatus = PaymentStatuses.Active,
                InvoiceStatus = InvoiceStatuses.Issued,
            }));

            db.Add(payment);
            audit.Add(AuditActions.PaymentRecorded, AuditEntityTypes.Payment, payment.Id.ToString(), new Dictionary<string, object?>
            {
                ["customerId"] = payment.CustomerId,
                ["currency"] = payment.Currency,
                ["amount"] = payment.Amount,
                ["method"] = payment.Method,
                ["paymentDate"] = payment.PaymentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["allocationCount"] = payment.Allocations.Count,
                ["invoiceNumbers"] = InvoiceNumbers(payment.Allocations.Select(allocation => invoices[allocation.InvoiceId].Number!)),
                ["allocations"] = string.Join(", ", payment.Allocations
                    .Select(allocation => (Number: invoices[allocation.InvoiceId].Number!, allocation.Amount))
                    .OrderBy(pair => pair.Number, StringComparer.Ordinal)
                    .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Number}={Currencies.AtScale(payment.Currency, pair.Amount)}"))),
            });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: PaymentConfiguration.IdempotencyIndexName })
            {
                // The key was committed concurrently (for other invoices): roll back and replay.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await ReplayAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                    ?? throw new InvalidOperationException("The idempotency key was taken, but no payment with it exists.");
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { ConstraintName: PaymentAllocationConfiguration.WithinTotalConstraintName or PaymentAllocationConfiguration.ActiveInvoiceIssuedConstraintName } database)
            {
                // Not reachable while the invoices are locked and checked first; the database guards are final.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return AdministrationResult.Conflict<PaymentResponse>(database.ConstraintName == PaymentAllocationConfiguration.WithinTotalConstraintName
                    ? PaymentErrorCodes.ExceedsOutstanding
                    : PaymentErrorCodes.InvoiceNotPayable);
            }

            await transaction.CommitAsync(cancellationToken);
            paymentId = payment.Id;
        }

        db.ChangeTracker.Clear();
        return await GetAsync(paymentId, caller.CanSeePrices, cancellationToken);
    }

    // ---- Reversal ---------------------------------------------------------------------------------

    /// <summary>
    /// Reverses an active payment with a reason (D016): only its status changes (the database moves its
    /// allocations to <c>Reversed</c> in the same statement, so they stop counting and the invoices owe the
    /// amounts again). Nothing is deleted; amounts, date, method and allocations stay as history. Locks the
    /// allocated invoices by id, then the payment row (the recording order), so a cancellation of one of the
    /// invoices waits and then sees the reversal.
    /// </summary>
    /// <returns>The reversed payment; 404; 409 <c>concurrency_conflict</c>, <c>payment_transition_not_allowed</c>.</returns>
    public async Task<AdministrationResult<PaymentResponse>> ReverseAsync(Guid id, ReversePaymentRequest request, PaymentCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Allocations never change, so the invoice ids can be read before any lock.
        var invoiceIds = await db.Set<PaymentAllocation>().AsNoTracking()
            .Where(allocation => allocation.PaymentId == id)
            .Select(allocation => allocation.InvoiceId)
            .ToArrayAsync(cancellationToken);
        await LockInvoicesAsync(invoiceIds, cancellationToken);

        var locked = await db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM billing.payments WHERE "Id" = {id} FOR UPDATE""").ToListAsync(cancellationToken);
        if (locked.Count == 0)
        {
            return AdministrationResult.NotFound<PaymentResponse>();
        }

        var payment = await db.Set<Payment>().Include(row => row.Allocations).ThenInclude(allocation => allocation.Invoice).SingleAsync(row => row.Id == id, cancellationToken);
        if (payment.Version != request.Version)
        {
            return AdministrationResult.Conflict<PaymentResponse>(AdministrationErrorCodes.ConcurrencyConflict);
        }

        if (!PaymentRules.CanReverse(payment.Status))
        {
            return AdministrationResult.Conflict<PaymentResponse>(PaymentErrorCodes.TransitionNotAllowed);
        }

        var reason = request.Reason.Trim();
        payment.Status = PaymentStatuses.Reversed; // the allocations follow in the database
        payment.ReversedAt = timeProvider.GetUtcNow().UtcDateTime;
        payment.ReversedByUserId = caller.UserId;
        payment.ReversalReason = reason;
        db.Entry(payment).Property(row => row.Version).OriginalValue = request.Version;

        audit.Add(AuditActions.PaymentReversed, AuditEntityTypes.Payment, payment.Id.ToString(), new Dictionary<string, object?>
        {
            ["status"] = AuditLog.Change(PaymentStatuses.Active, PaymentStatuses.Reversed),
            ["reason"] = reason,
            ["customerId"] = payment.CustomerId,
            ["currency"] = payment.Currency,
            ["method"] = payment.Method,
            ["paymentDate"] = payment.PaymentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["allocationCount"] = payment.Allocations.Count,
            ["invoiceNumbers"] = InvoiceNumbers(payment.Allocations.Select(allocation => allocation.Invoice!.Number!)),
        });

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(id, caller.CanSeePrices, cancellationToken);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    /// <summary>Locks the invoice rows by id (<c>FOR UPDATE</c>, until commit); returns the ids that exist.</summary>
    private async Task<List<Guid>> LockInvoicesAsync(Guid[] invoiceIds, CancellationToken cancellationToken) =>
        invoiceIds.Length == 0
            ? []
            : await db.Database
                .SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM billing.invoices WHERE "Id" = ANY({invoiceIds}) ORDER BY "Id" FOR UPDATE""")
                .ToListAsync(cancellationToken);

    /// <summary>The payment for a repeated key, or 409 for a reused key; null when the key is new.</summary>
    private async Task<AdministrationResult<PaymentResponse>?> ReplayAsync(Guid idempotencyKey, string fingerprint, PaymentCaller caller, CancellationToken cancellationToken)
    {
        var original = await db.Set<Payment>().AsNoTracking()
            .Where(payment => payment.IdempotencyKey == idempotencyKey)
            .Select(payment => new { payment.Id, payment.RequestFingerprint, payment.CreatedByUserId })
            .SingleOrDefaultAsync(cancellationToken);
        if (original is null)
        {
            return null;
        }

        return original.CreatedByUserId == caller.UserId && original.RequestFingerprint == fingerprint
            ? await GetAsync(original.Id, caller.CanSeePrices, cancellationToken)
            : AdministrationResult.Conflict<PaymentResponse>(PaymentErrorCodes.IdempotencyKeyReused);
    }

    /// <summary>
    /// SHA-256 of the normalized recording request (amounts without trailing zeros, allocations by invoice
    /// id, trimmed text), so a retry matches its original and a different request with the same key doesn't.
    /// </summary>
    private static string Fingerprint(RecordPaymentRequest request)
    {
        var canonical = new
        {
            request.CustomerId,
            request.Currency,
            Amount = Normalize(request.Amount),
            request.Method,
            request.PaymentDate,
            Reference = Clean(request.Reference),
            Notes = Clean(request.Notes),
            Allocations = request.Allocations
                .OrderBy(allocation => allocation.InvoiceId)
                .Select(allocation => new { allocation.InvoiceId, Amount = Normalize(allocation.Amount) }),
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, FingerprintJson))));
    }

    private static string Normalize(decimal amount) => amount.ToString("0.############################", CultureInfo.InvariantCulture);

    private static string InvoiceNumbers(IEnumerable<string> numbers) => string.Join(", ", numbers.Order(StringComparer.Ordinal));

    private static PaymentResponse ToResponse(Payment payment, bool includePrices) => new(
        payment.Id,
        new InvoicePartyReference(payment.CustomerId, payment.Customer!.Name),
        payment.Currency,
        includePrices ? Currencies.AtScale(payment.Currency, payment.Amount) : null,
        payment.Method,
        payment.PaymentDate,
        payment.Reference,
        payment.Notes,
        payment.Status,
        [.. payment.Allocations
            .Select(allocation => new PaymentAllocationResponse(
                allocation.InvoiceId,
                allocation.Invoice!.Number!,
                includePrices ? Currencies.AtScale(payment.Currency, allocation.Amount) : null))
            .OrderBy(allocation => allocation.InvoiceNumber, StringComparer.Ordinal)],
        payment.CreatedAt,
        payment.ReversedAt,
        payment.ReversalReason,
        payment.Version);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
