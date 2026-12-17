using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DentalLab.Application.Audit;
using DentalLab.Application.Catalog;
using DentalLab.Application.Common;
using DentalLab.Application.Documents;
using DentalLab.Application.Identity;
using DentalLab.Application.Orders;
using DentalLab.Application.Quotations;
using DentalLab.Domain.Catalog;
using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using DentalLab.Domain.Orders;
using DentalLab.Domain.Quotations;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Orders;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace DentalLab.Infrastructure.Quotations;

/// <summary>
/// Quotations (T20, D011): direct drafts priced by the server, drafts copied from an order with the
/// order's stored price snapshots, draft editing with optimistic concurrency, idempotent issuance
/// (number, issue date, PDF snapshot, audit in one transaction; the PDF is generated after the commit)
/// and cancellation with a reason. Issued quotations are immutable; nothing is ever deleted.
/// </summary>
/// <remarks>
/// <para>Every mutation runs in one transaction that first locks the quotation row (<c>FOR UPDATE</c>),
/// then reads eligibility rows <c>FOR SHARE</c> in the order customer, dentist, products (by id), and
/// writes the quotation row with the client's version as the expected <c>xmin</c> (stale → 409
/// <c>concurrency_conflict</c>). No lock or transaction is held while the PDF is rendered.</para>
/// <para>The patient reference is never logged, audited (only "changed") or echoed in an error.</para>
/// </remarks>
public sealed class QuotationService(
    DentalLabDbContext db,
    AuditLog audit,
    CustomerService customers,
    CatalogService catalog,
    PriceResolver prices,
    DocumentNumberAllocator numbers,
    DocumentPdfService pdfs,
    OrderService orders,
    TimeProvider timeProvider)
{
    private const string IssueIdempotencyIndexName = "IX_quotations_IssueIdempotencyKey";
    private const string OrderIdempotencyIndexName = "IX_orders_IdempotencyKey";
    private const string OrderSourceQuotationIndexName = "IX_orders_SourceQuotationId";

    // ---- Reading ----------------------------------------------------------------------------------

    /// <summary>
    /// The prices new quotation lines of these products would get now (T22 quotation editor): the same
    /// read-only preview as order entry (<see cref="PriceResolver"/>: customer price → standard price in
    /// the currency → missing). Nothing is stored; creating or editing the draft prices again.
    /// </summary>
    public Task<IReadOnlyList<OrderPricePreviewItem>> PreviewPricesAsync(OrderPricePreviewQuery query, CancellationToken cancellationToken) =>
        orders.PreviewPricesAsync(query, cancellationToken);

    /// <summary>Quotations, newest first, filtered server-side and paged. <see cref="QuotationSummaryResponse.Total"/> only with <paramref name="includePrices"/>.</summary>
    public async Task<PagedResult<QuotationSummaryResponse>> ListAsync(PageRequest paging, QuotationListFilter filter, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Quotation>().AsNoTracking();
        if (filter.CustomerId is { } customerId)
        {
            query = query.Where(quotation => quotation.CustomerId == customerId);
        }

        if (filter.Status is { } status)
        {
            query = query.Where(quotation => quotation.Status == status);
        }

        if (filter.Currency is { } currency)
        {
            query = query.Where(quotation => quotation.Currency == currency);
        }

        if (filter.IssueDateFrom is { } from)
        {
            query = query.Where(quotation => quotation.IssueDate != null && quotation.IssueDate >= from);
        }

        if (filter.IssueDateTo is { } to)
        {
            query = query.Where(quotation => quotation.IssueDate != null && quotation.IssueDate <= to);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + CatalogService.EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(quotation =>
                (quotation.Number != null && EF.Functions.ILike(quotation.Number, pattern, @"\"))
                || EF.Functions.ILike(quotation.Customer!.Name, pattern, @"\")
                || (quotation.PatientReference != null && EF.Functions.ILike(quotation.PatientReference, pattern, @"\")));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(quotation => quotation.CreatedAt)
            .ThenByDescending(quotation => quotation.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(quotation => new
            {
                quotation.Id,
                quotation.Number,
                quotation.Status,
                quotation.CustomerId,
                CustomerName = quotation.Customer!.Name,
                quotation.DentistId,
                DentistName = quotation.Dentist == null ? null : quotation.Dentist.FullName,
                quotation.PatientReference,
                quotation.SourceOrderId,
                SourceOrderNumber = quotation.SourceOrder == null ? null : quotation.SourceOrder.Number,
                quotation.Currency,
                quotation.IssueDate,
                quotation.ValidUntil,
                ItemCount = quotation.Items.Count,
                quotation.Total,
                quotation.CreatedAt,
                ConvertedOrderId = db.Set<Order>().Where(order => order.SourceQuotationId == quotation.Id).Select(order => (Guid?)order.Id).FirstOrDefault(),
                ConvertedOrderNumber = db.Set<Order>().Where(order => order.SourceQuotationId == quotation.Id).Select(order => order.Number).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(row => new QuotationSummaryResponse(
            row.Id,
            row.Number,
            row.Status,
            new QuotationPartyReference(row.CustomerId, row.CustomerName),
            row.DentistId is { } dentistId ? new QuotationPartyReference(dentistId, row.DentistName!) : null,
            row.PatientReference,
            row.SourceOrderId is { } orderId ? new QuotationOrderReference(orderId, row.SourceOrderNumber!) : null,
            row.Currency,
            row.IssueDate,
            row.ValidUntil,
            row.ItemCount,
            includePrices ? Currencies.AtScale(row.Currency, row.Total) : null,
            row.CreatedAt,
            row.ConvertedOrderId is { } convertedId ? new QuotationOrderReference(convertedId, row.ConvertedOrderNumber!) : null))
            .ToList();

        return new PagedResult<QuotationSummaryResponse>(items, paging.Page, paging.PageSize, total);
    }

    public async Task<AdministrationResult<QuotationResponse>> GetAsync(Guid id, bool includePrices, CancellationToken cancellationToken)
    {
        var quotation = await db.Set<Quotation>().AsNoTracking()
            .Include(row => row.Customer)
            .Include(row => row.Dentist)
            .Include(row => row.SourceOrder)
            .Include(row => row.Items)
            .AsSplitQuery()
            .SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (quotation is null)
        {
            return AdministrationResult.NotFound<QuotationResponse>();
        }

        var converted = await db.Set<Order>().AsNoTracking()
            .Where(order => order.SourceQuotationId == id)
            .Select(order => new QuotationOrderReference(order.Id, order.Number))
            .SingleOrDefaultAsync(cancellationToken);
        return AdministrationResult.Ok(ToResponse(quotation, includePrices) with { ConvertedOrder = converted });
    }

    // ---- Creation ---------------------------------------------------------------------------------

    /// <summary>
    /// Creates a direct draft. Customer, dentist and products are checked (locked until commit) and every
    /// line is priced now through <see cref="PriceResolver"/> in the quotation currency; a manual price
    /// needs <c>Prices.Override</c>. Drafts consume no number.
    /// </summary>
    /// <returns>The draft; or 400, 403 <c>price_override_forbidden</c>, 409 <c>customer_inactive</c>, <c>dentist_inactive</c>, <c>product_inactive</c>, <c>price_missing</c>.</returns>
    public async Task<AdministrationResult<QuotationResponse>> CreateAsync(CreateQuotationRequest request, QuotationCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        var lines = request.Items.Select(Normalize).ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var usable = await customers.CheckUsableForNewDocumentAsync(request.CustomerId, request.DentistId, cancellationToken);
        if (!usable.Succeeded)
        {
            return Fail(usable.Error!);
        }

        var productIds = lines.Select(line => line.ProductId).ToList();
        var productsUsable = await catalog.CheckUsableForNewDocumentAsync(productIds, index => $"items[{index}].productId", cancellationToken);
        if (!productsUsable.Succeeded)
        {
            return Fail(productsUsable.Error!);
        }

        var resolved = await prices.ResolveAsync(request.CustomerId, request.Currency, productIds, cancellationToken);
        var snapshots = await ProductSnapshotsAsync(productIds, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var quotation = new Quotation
        {
            Id = Guid.NewGuid(),
            CustomerId = request.CustomerId,
            DentistId = request.DentistId,
            PatientReference = Clean(request.PatientReference),
            Currency = request.Currency,
            Status = QuotationStatuses.Draft,
            ValidUntil = request.ValidUntil,
            Notes = Clean(request.Notes),
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByUserId = caller.UserId,
        };

        for (var index = 0; index < lines.Count; index++)
        {
            var item = NewItem(quotation.Currency, index, lines[index], resolved, snapshots, caller, out var error);
            if (item is null)
            {
                return Fail(error!);
            }

            quotation.Items.Add(item);
        }

        if (!TrySetTotal(quotation))
        {
            return AdministrationResult.Invalid<QuotationResponse>("items", QuotationMessages.Total);
        }

        db.Add(quotation);
        audit.Add(AuditActions.QuotationCreated, AuditEntityTypes.Quotation, quotation.Id.ToString(), CreatedChanges(quotation, null));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(quotation.Id, caller.CanSeePrices, cancellationToken);
    }

    /// <summary>
    /// Creates a draft from an existing order (D011): the order's customer, dentist, patient reference,
    /// currency and lines are copied with their stored product and price snapshots (never repriced). The
    /// order is only read: later changes to either side never affect the other. The customer, dentist and
    /// products must still be usable for a new document. A cancelled order can't be copied (D011
    /// amendment); a quotation copied earlier stays valid if the order is cancelled later.
    /// </summary>
    /// <remarks>
    /// The order row is locked <c>FOR SHARE</c> first (before customer, dentist and products), so a
    /// concurrent cancellation or edit of the order waits for this transaction, and a cancellation that
    /// committed first is seen here.
    /// </remarks>
    /// <returns>The draft; or 400 on <c>orderId</c> for an unknown order, 409 <c>quotation_source_order_cancelled</c>, <c>customer_inactive</c>, <c>dentist_inactive</c>, <c>product_inactive</c>.</returns>
    public async Task<AdministrationResult<QuotationResponse>> CreateFromOrderAsync(CreateQuotationFromOrderRequest request, QuotationCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var status = await db.Database
            .SqlQuery<string>($"""SELECT "Status" AS "Value" FROM orders.orders WHERE "Id" = {request.OrderId} FOR SHARE""")
            .ToListAsync(cancellationToken);
        if (status.Count == 0)
        {
            return AdministrationResult.Invalid<QuotationResponse>("orderId", "The order does not exist.");
        }

        if (!QuotationLifecycle.AcceptsSourceOrder(status[0]))
        {
            return AdministrationResult.Conflict<QuotationResponse>(QuotationErrorCodes.SourceOrderCancelled);
        }

        // The locked row can't change until commit, so the order and its lines are a consistent state.
        var order = await db.Set<Order>().AsNoTracking().Include(row => row.Items).SingleAsync(row => row.Id == request.OrderId, cancellationToken);

        var usable = await customers.CheckUsableForNewDocumentAsync(order.CustomerId, order.DentistId, cancellationToken);
        if (!usable.Succeeded)
        {
            return Fail(usable.Error!);
        }

        var sourceItems = order.Items.OrderBy(item => item.LineNumber).ToList();
        var productsUsable = await catalog.CheckUsableForNewDocumentAsync([.. sourceItems.Select(item => item.ProductId)], index => "orderId", cancellationToken);
        if (!productsUsable.Succeeded)
        {
            return Fail(productsUsable.Error!);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var quotation = new Quotation
        {
            Id = Guid.NewGuid(),
            CustomerId = order.CustomerId,
            DentistId = order.DentistId,
            PatientReference = order.PatientReference,
            SourceOrderId = order.Id,
            Currency = order.Currency,
            Status = QuotationStatuses.Draft,
            ValidUntil = request.ValidUntil,
            Notes = Clean(request.Notes),
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByUserId = caller.UserId,
        };

        for (var index = 0; index < sourceItems.Count; index++)
        {
            var source = sourceItems[index];
            quotation.Items.Add(new QuotationItem
            {
                Id = Guid.NewGuid(),
                Currency = quotation.Currency,
                LineNumber = index + 1,
                ProductId = source.ProductId,
                ProductCode = source.ProductCode,
                ProductName = source.ProductName,
                ProductUnit = source.ProductUnit,
                Quantity = source.Quantity,
                Teeth = [.. source.Teeth],
                Arch = source.Arch,
                Shade = source.Shade,
                StandardPrice = source.StandardPrice,
                SuggestedPrice = source.SuggestedPrice,
                UnitPrice = source.UnitPrice,
                PriceSource = source.PriceSource,
                LineTotal = source.LineTotal,
            });
        }

        if (!TrySetTotal(quotation))
        {
            return AdministrationResult.Invalid<QuotationResponse>("orderId", QuotationMessages.Total);
        }

        db.Add(quotation);
        audit.Add(AuditActions.QuotationCreated, AuditEntityTypes.Quotation, quotation.Id.ToString(), CreatedChanges(quotation, order.Number));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(quotation.Id, caller.CanSeePrices, cancellationToken);
    }

    // ---- Draft editing ----------------------------------------------------------------------------

    /// <summary>Replaces the non-financial details of a draft. A newly chosen dentist must be an active contact of the customer.</summary>
    public async Task<AdministrationResult<QuotationResponse>> UpdateAsync(Guid id, UpdateQuotationRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await LockAsync(id, includeItems: false, cancellationToken);
        if (quotation is null)
        {
            return AdministrationResult.NotFound<QuotationResponse>();
        }

        if (CheckEditable(quotation, request.Version) is { } notEditable)
        {
            return notEditable;
        }

        var changes = new Dictionary<string, object?>();
        if (quotation.DentistId != request.DentistId)
        {
            if (request.DentistId is { } dentistId)
            {
                var usable = await customers.CheckDentistUsableAsync(quotation.CustomerId, dentistId, cancellationToken);
                if (!usable.Succeeded)
                {
                    return Fail(usable.Error!);
                }
            }

            changes["dentistId"] = AuditLog.Change(quotation.DentistId, request.DentistId);
            quotation.DentistId = request.DentistId;
        }

        if (quotation.ValidUntil != request.ValidUntil)
        {
            changes["validUntil"] = AuditLog.Change(quotation.ValidUntil, request.ValidUntil);
            quotation.ValidUntil = request.ValidUntil;
        }

        var notes = Clean(request.Notes);
        if (quotation.Notes != notes)
        {
            changes["notesChanged"] = true;
            quotation.Notes = notes;
        }

        var patientReference = Clean(request.PatientReference);
        if (quotation.PatientReference != patientReference)
        {
            changes["patientReferenceChanged"] = true;
            quotation.PatientReference = patientReference;
        }

        return await SaveEditAsync(transaction, quotation, request.Version, AuditActions.QuotationUpdated, changes, includePrices, cancellationToken);
    }

    /// <summary>
    /// Replaces the lines of a draft. Existing lines (by <c>id</c>) keep their product and price snapshot
    /// (never repriced): quantity, teeth, arch and shade may change, and a different unit price is an
    /// authorized manual price (<c>Prices.Override</c>). New lines need active products and are priced
    /// now. Omitted lines are removed. Totals are recomputed by the server.
    /// </summary>
    public async Task<AdministrationResult<QuotationResponse>> ReplaceItemsAsync(Guid id, ReplaceQuotationItemsRequest request, QuotationCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await LockAsync(id, includeItems: true, cancellationToken);
        if (quotation is null)
        {
            return AdministrationResult.NotFound<QuotationResponse>();
        }

        if (CheckEditable(quotation, request.Version) is { } notEditable)
        {
            return notEditable;
        }

        var lines = request.Items.Select(Normalize).ToList();
        var existing = quotation.Items.ToDictionary(item => item.Id);
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Id is { } lineId)
            {
                if (!existing.TryGetValue(lineId, out var current))
                {
                    return AdministrationResult.Invalid<QuotationResponse>($"items[{index}].id", "The line doesn't belong to the quotation.");
                }

                if (current.ProductId != lines[index].ProductId)
                {
                    return AdministrationResult.Invalid<QuotationResponse>($"items[{index}].productId", "The product of an existing line can't be changed; remove the line and add a new one.");
                }
            }
        }

        var added = Enumerable.Range(0, lines.Count).Where(index => lines[index].Id is null).ToList();
        var addedProductIds = added.Select(index => lines[index].ProductId).ToList();
        var productsUsable = await catalog.CheckUsableForNewDocumentAsync(addedProductIds, position => $"items[{added[position]}].productId", cancellationToken);
        if (!productsUsable.Succeeded)
        {
            return Fail(productsUsable.Error!);
        }

        var resolved = await prices.ResolveAsync(quotation.CustomerId, quotation.Currency, addedProductIds, cancellationToken);
        var snapshots = await ProductSnapshotsAsync(addedProductIds, cancellationToken);

        var itemCountBefore = quotation.Items.Count;
        var totalBefore = quotation.Total;
        var changed = 0;
        var kept = new HashSet<Guid>();
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.Id is { } lineId)
            {
                var item = existing[lineId];
                kept.Add(lineId);
                var unitPrice = item.UnitPrice;
                var source = item.PriceSource;
                if (line.UnitPrice is { } manual && manual != item.UnitPrice)
                {
                    if (!caller.CanOverridePrices)
                    {
                        return Fail(new AdministrationError(AdministrationFailure.Forbidden, PricingErrorCodes.PriceOverrideForbidden));
                    }

                    if (!Currencies.IsValidAmount(quotation.Currency, manual))
                    {
                        return AdministrationResult.Invalid<QuotationResponse>($"items[{index}].unitPrice", PricingMessages.Amount);
                    }

                    unitPrice = manual;
                    source = PriceSources.Manual;
                }

                var isChanged = item.LineNumber != index + 1 || item.Quantity != line.Quantity || !item.Teeth.SequenceEqual(line.Teeth)
                    || item.Arch != line.Arch || item.Shade != line.Shade || item.UnitPrice != unitPrice || item.PriceSource != source;
                if (!isChanged)
                {
                    continue;
                }

                changed++;
                item.LineNumber = index + 1;
                item.Quantity = line.Quantity;
                item.Teeth = line.Teeth;
                item.Arch = line.Arch;
                item.Shade = line.Shade;
                item.UnitPrice = unitPrice;
                item.PriceSource = source;
                if (!TrySetLineTotal(item))
                {
                    return AdministrationResult.Invalid<QuotationResponse>($"items[{index}].quantity", QuotationMessages.Total);
                }
            }
            else
            {
                var item = NewItem(quotation.Currency, index, line, resolved, snapshots, caller, out var error);
                if (item is null)
                {
                    return Fail(error!);
                }

                item.QuotationId = quotation.Id;
                quotation.Items.Add(item);
                db.Add(item);
            }
        }

        var removed = quotation.Items.Where(item => existing.ContainsKey(item.Id) && !kept.Contains(item.Id)).ToList();
        foreach (var item in removed)
        {
            quotation.Items.Remove(item);
            db.Remove(item);
        }

        if (!TrySetTotal(quotation))
        {
            return AdministrationResult.Invalid<QuotationResponse>("items", QuotationMessages.Total);
        }

        var changes = new Dictionary<string, object?>();
        if (added.Count > 0 || removed.Count > 0 || changed > 0)
        {
            changes["currency"] = quotation.Currency;
            changes["itemCount"] = AuditLog.Change(itemCountBefore, quotation.Items.Count);
            changes["addedCount"] = added.Count;
            changes["removedCount"] = removed.Count;
            changes["changedCount"] = changed;
            changes["total"] = AuditLog.Change(totalBefore, quotation.Total);
        }

        return await SaveEditAsync(transaction, quotation, request.Version, AuditActions.QuotationItemsUpdated, changes, caller.CanSeePrices, cancellationToken);
    }

    // ---- Issuance ---------------------------------------------------------------------------------

    /// <summary>
    /// Issues a draft, idempotently for <paramref name="idempotencyKey"/>. In one transaction: the
    /// quotation row is locked, version and status are checked, the customer, dentist and products are
    /// checked again (locked), the number <c>QUO-YYYY-NNNNN</c> and the Europe/Tirane issue date are
    /// assigned, the complete PDF snapshot (laboratory settings and logo reference, customer, lines,
    /// totals, the quotation patient-reference setting) is stored as a Pending PDF, and the audit entry
    /// is written. After the commit the PDF is generated; a generation failure leaves the quotation
    /// issued and the PDF pending for the recovery service.
    /// </summary>
    /// <returns>
    /// The issued quotation (also for a retry of the same request by the same user, even after it was
    /// issued); 404; 409 <c>idempotency_key_reused</c>, <c>concurrency_conflict</c>,
    /// <c>quotation_transition_not_allowed</c>, <c>customer_inactive</c>, <c>dentist_inactive</c>,
    /// <c>product_inactive</c>, <c>laboratory_settings_incomplete</c>.
    /// </returns>
    public async Task<AdministrationResult<QuotationResponse>> IssueAsync(Guid id, Guid idempotencyKey, IssueQuotationRequest request, QuotationCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        var fingerprint = IssueFingerprint(id, request.Version);
        if (await ReplayIssueAsync(idempotencyKey, fingerprint, caller, cancellationToken) is { } replay)
        {
            return replay;
        }

        Guid pdfId;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var quotation = await LockAsync(id, includeItems: true, cancellationToken);
            if (quotation is null)
            {
                return AdministrationResult.NotFound<QuotationResponse>();
            }

            // A concurrent request with this key may have issued it while this one waited for the lock.
            if (quotation.IssueIdempotencyKey == idempotencyKey)
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await ReplayIssueAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                    ?? throw new InvalidOperationException("The quotation carries the key, but no replay was found.");
            }

            if (quotation.Version != request.Version)
            {
                return AdministrationResult.Conflict<QuotationResponse>(AdministrationErrorCodes.ConcurrencyConflict);
            }

            if (!QuotationLifecycle.CanIssue(quotation.Status))
            {
                return AdministrationResult.Conflict<QuotationResponse>(QuotationErrorCodes.TransitionNotAllowed);
            }

            // Eligibility again at issuance (locked until commit): customer → dentist → products.
            var usable = await customers.CheckUsableForNewDocumentAsync(quotation.CustomerId, quotation.DentistId, cancellationToken);
            if (!usable.Succeeded)
            {
                return Fail(usable.Error!);
            }

            var items = quotation.Items.OrderBy(item => item.LineNumber).ToList();
            var productsUsable = await catalog.CheckUsableForNewDocumentAsync([.. items.Select(item => item.ProductId)], index => $"items[{index}].productId", cancellationToken);
            if (!productsUsable.Succeeded)
            {
                return Fail(productsUsable.Error!);
            }

            var (laboratory, printPatientReferences) = await pdfs.CaptureLaboratoryAsync(DocumentTypes.Quotation, quotation.Currency, cancellationToken);
            if (string.IsNullOrWhiteSpace(laboratory.Name))
            {
                return AdministrationResult.Conflict<QuotationResponse>(QuotationErrorCodes.LaboratorySettingsIncomplete);
            }

            var customer = await db.Set<Customer>().AsNoTracking().SingleAsync(row => row.Id == quotation.CustomerId, cancellationToken);
            var dentistName = quotation.DentistId is { } dentistId
                ? await db.Set<Dentist>().AsNoTracking().Where(row => row.Id == dentistId).Select(row => row.FullName).SingleAsync(cancellationToken)
                : null;
            var orderNumber = quotation.SourceOrderId is { } orderId
                ? await db.Set<Order>().AsNoTracking().Where(row => row.Id == orderId).Select(row => row.Number).SingleAsync(cancellationToken)
                : null;

            // The number and date come last: everything before can still fail without touching the sequence.
            var issueDate = BusinessCalendar.Today(timeProvider);
            var number = await numbers.AllocateAsync(DocumentTypes.Quotation, cancellationToken);
            var snapshot = new DocumentSnapshot(
                DocumentTypes.Quotation,
                number,
                issueDate,
                quotation.Currency,
                laboratory,
                new CustomerSnapshot(customer.Name, customer.BusinessIdentifier, customer.Address, customer.Phone, customer.Email),
                dentistName,
                quotation.ValidUntil,
                printPatientReferences,
                [.. items.Select(item => new DocumentLineSnapshot(item.ProductCode, item.ProductName, orderNumber, quotation.PatientReference, item.Quantity, item.UnitPrice, item.LineTotal))],
                quotation.Total,
                quotation.Notes);
            pdfId = pdfs.Enqueue(quotation.Id, snapshot);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            quotation.Number = number;
            quotation.IssueDate = issueDate;
            quotation.IssuedAt = now;
            quotation.IssuedByUserId = caller.UserId;
            quotation.IssueIdempotencyKey = idempotencyKey;
            quotation.IssueRequestFingerprint = fingerprint;
            quotation.PdfId = pdfId;
            quotation.Status = QuotationStatuses.Issued;
            quotation.UpdatedAt = now;
            db.Entry(quotation).Property(row => row.Version).OriginalValue = request.Version;

            audit.Add(AuditActions.QuotationIssued, AuditEntityTypes.Quotation, quotation.Id.ToString(), new Dictionary<string, object?>
            {
                ["number"] = number,
                ["status"] = AuditLog.Change(QuotationStatuses.Draft, QuotationStatuses.Issued),
                ["customerId"] = quotation.CustomerId,
                ["currency"] = quotation.Currency,
                ["issueDate"] = issueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["itemCount"] = items.Count,
                ["total"] = quotation.Total,
            });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: IssueIdempotencyIndexName })
            {
                // The key was committed concurrently for another quotation: roll back (releasing the number) and replay.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await ReplayIssueAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                    ?? throw new InvalidOperationException("The idempotency key was taken, but no quotation with it exists.");
            }

            await transaction.CommitAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();

        // After the commit, without any transaction or lock: a failure is recorded on the PDF row and
        // retried by the recovery service; the issued quotation is never affected.
        try
        {
            await pdfs.GenerateAsync(pdfId, onDemand: false, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The claim was released; the recovery service generates the PDF later.
        }

        db.ChangeTracker.Clear();
        return await GetAsync(id, caller.CanSeePrices, cancellationToken);
    }

    // ---- Cancellation -----------------------------------------------------------------------------

    /// <summary>
    /// Cancels a draft or an issued quotation with a reason (D013). The number, lines, snapshots and the
    /// original PDF are kept unchanged. A cancelled quotation can't be cancelled again, and a converted
    /// one can't be cancelled at all (D011), even after its order was cancelled.
    /// </summary>
    /// <remarks>
    /// The quotation row is locked first, as by the conversion, so of a concurrent cancellation and
    /// conversion exactly one succeeds and the other sees its result.
    /// </remarks>
    public async Task<AdministrationResult<QuotationResponse>> CancelAsync(Guid id, QuotationReasonRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var quotation = await LockAsync(id, includeItems: false, cancellationToken);
        if (quotation is null)
        {
            return AdministrationResult.NotFound<QuotationResponse>();
        }

        if (quotation.Version != request.Version)
        {
            return AdministrationResult.Conflict<QuotationResponse>(AdministrationErrorCodes.ConcurrencyConflict);
        }

        if (await IsConvertedAsync(id, cancellationToken))
        {
            return AdministrationResult.Conflict<QuotationResponse>(QuotationErrorCodes.AlreadyConverted);
        }

        if (!QuotationLifecycle.CanCancel(quotation.Status))
        {
            return AdministrationResult.Conflict<QuotationResponse>(QuotationErrorCodes.TransitionNotAllowed);
        }

        var changes = new Dictionary<string, object?>
        {
            ["number"] = quotation.Number,
            ["status"] = AuditLog.Change(quotation.Status, QuotationStatuses.Cancelled),
            ["reason"] = request.Reason.Trim(),
        };
        quotation.Status = QuotationStatuses.Cancelled;
        return await SaveEditAsync(transaction, quotation, request.Version, AuditActions.QuotationCancelled, changes, includePrices, cancellationToken);
    }

    // ---- Conversion (T21) -------------------------------------------------------------------------

    /// <summary>
    /// Converts an issued direct quotation into a new <c>Pending</c> order (D011), once and idempotently
    /// for <paramref name="idempotencyKey"/>. In one transaction: the quotation row is locked, the version,
    /// status, origin and earlier conversion are checked, the customer, dentist and products are checked
    /// again (locked), the order is created from the quotation's stored snapshots (never repriced) with
    /// the next <c>ORD</c> number, and both audit entries are written. The quotation itself, its number,
    /// snapshots and PDF are not changed; <c>ValidUntil</c> and the PDF state are not conditions.
    /// </summary>
    /// <returns>
    /// The new order (also for a retry of the same request by the same user, before any status or version
    /// check); 404; 409 <c>idempotency_key_reused</c>, <c>concurrency_conflict</c>,
    /// <c>quotation_already_converted</c>, <c>quotation_transition_not_allowed</c> (not issued),
    /// <c>quotation_created_from_order</c>, <c>customer_inactive</c>, <c>dentist_inactive</c>, <c>product_inactive</c>.
    /// </returns>
    public async Task<AdministrationResult<OrderResponse>> ConvertToOrderAsync(Guid id, Guid idempotencyKey, ConvertQuotationRequest request, QuotationCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        var fingerprint = ConvertFingerprint(id, request.Version);
        if (await ReplayConversionAsync(idempotencyKey, fingerprint, caller, cancellationToken) is { } replay)
        {
            return replay;
        }

        Guid orderId;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var quotation = await LockAsync(id, includeItems: true, cancellationToken);
            if (quotation is null)
            {
                return AdministrationResult.NotFound<OrderResponse>();
            }

            // A concurrent request with this key may have converted it while this one waited for the lock.
            var existingKey = await db.Set<Order>().AsNoTracking()
                .Where(order => order.SourceQuotationId == id)
                .Select(order => (Guid?)order.IdempotencyKey)
                .SingleOrDefaultAsync(cancellationToken);
            if (existingKey == idempotencyKey)
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await ReplayConversionAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                    ?? throw new InvalidOperationException("The order carries the key, but no replay was found.");
            }

            if (quotation.Version != request.Version)
            {
                return AdministrationResult.Conflict<OrderResponse>(AdministrationErrorCodes.ConcurrencyConflict);
            }

            switch (QuotationLifecycle.CheckConversion(quotation.Status, quotation.SourceOrderId is not null, existingKey is not null))
            {
                case QuotationConversionRefusal.AlreadyConverted:
                    return AdministrationResult.Conflict<OrderResponse>(QuotationErrorCodes.AlreadyConverted);
                case QuotationConversionRefusal.Status:
                    return AdministrationResult.Conflict<OrderResponse>(QuotationErrorCodes.TransitionNotAllowed);
                case QuotationConversionRefusal.CreatedFromOrder:
                    return AdministrationResult.Conflict<OrderResponse>(QuotationErrorCodes.CreatedFromOrder);
            }

            // A new operational order: the new-order eligibility rules apply (locked until commit).
            var usable = await customers.CheckUsableForNewDocumentAsync(quotation.CustomerId, quotation.DentistId, cancellationToken);
            if (!usable.Succeeded)
            {
                return AdministrationResult.Fail<OrderResponse>(usable.Error!);
            }

            var items = quotation.Items.OrderBy(item => item.LineNumber).ToList();
            var productsUsable = await catalog.CheckUsableForNewDocumentAsync([.. items.Select(item => item.ProductId)], index => $"items[{index}].productId", cancellationToken);
            if (!productsUsable.Succeeded)
            {
                return AdministrationResult.Fail<OrderResponse>(productsUsable.Error!);
            }

            var order = await orders.AddConvertedFromQuotationAsync(
                new ConvertedOrderSource(
                    quotation.Id,
                    quotation.Number!,
                    quotation.CustomerId,
                    quotation.DentistId,
                    quotation.PatientReference,
                    quotation.Currency,
                    [.. items.Select(item => new ConvertedOrderLine(
                        item.ProductId, item.ProductCode, item.ProductName, item.ProductUnit, item.Quantity, item.Teeth, item.Arch, item.Shade,
                        item.StandardPrice, item.SuggestedPrice, item.UnitPrice, item.PriceSource, item.LineTotal))],
                    quotation.Total,
                    caller.UserId,
                    idempotencyKey,
                    fingerprint),
                cancellationToken);

            audit.Add(AuditActions.QuotationConverted, AuditEntityTypes.Quotation, quotation.Id.ToString(), new Dictionary<string, object?>
            {
                ["number"] = quotation.Number,
                ["orderId"] = order.Id,
                ["orderNumber"] = order.Number,
            });

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: OrderIdempotencyIndexName })
            {
                // The key was committed concurrently by another request: roll back (releasing the number) and replay.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await ReplayConversionAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                    ?? throw new InvalidOperationException("The idempotency key was taken, but no order with it exists.");
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: OrderSourceQuotationIndexName })
            {
                // Not reachable while the quotation row is locked first; the unique index is the final guard.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return AdministrationResult.Conflict<OrderResponse>(QuotationErrorCodes.AlreadyConverted);
            }

            await transaction.CommitAsync(cancellationToken);
            orderId = order.Id;
        }

        db.ChangeTracker.Clear();
        return await orders.GetAsync(orderId, caller.CanSeePrices, cancellationToken);
    }

    // ---- PDF (T21) --------------------------------------------------------------------------------

    /// <summary>
    /// The original PDF of an issued (or issued and later cancelled) quotation, found through the
    /// quotation's own PDF reference. A PDF not generated yet is generated on demand under the T19 claim
    /// (never twice, never from current data). No transaction or lock is held while rendering or streaming.
    /// </summary>
    /// <returns>The download; 404; 409 <c>quotation_not_issued</c>; 503 <c>document_pdf_unavailable</c> (as a Conflict-kind error, mapped by the API).</returns>
    public async Task<AdministrationResult<DocumentPdfDownload>> OpenPdfAsync(Guid id, CancellationToken cancellationToken)
    {
        var quotation = await db.Set<Quotation>().AsNoTracking()
            .Where(row => row.Id == id)
            .Select(row => new { row.PdfId })
            .SingleOrDefaultAsync(cancellationToken);
        if (quotation is null)
        {
            return AdministrationResult.NotFound<DocumentPdfDownload>();
        }

        if (quotation.PdfId is null)
        {
            return AdministrationResult.Conflict<DocumentPdfDownload>(QuotationErrorCodes.NotIssued);
        }

        var download = await pdfs.OpenAsync(DocumentTypes.Quotation, id, cancellationToken);
        return download is null
            ? AdministrationResult.Conflict<DocumentPdfDownload>(QuotationErrorCodes.PdfUnavailable)
            : AdministrationResult.Ok(download);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    private Task<bool> IsConvertedAsync(Guid id, CancellationToken cancellationToken) =>
        db.Set<Order>().AnyAsync(order => order.SourceQuotationId == id, cancellationToken);

    /// <summary>The order of a repeated conversion key, or 409 for a reused key; null when the key is new.</summary>
    /// <remarks>Order keys are one namespace: a key used for creating an order is "reused" here (other fingerprint), and vice versa.</remarks>
    private async Task<AdministrationResult<OrderResponse>?> ReplayConversionAsync(Guid idempotencyKey, string fingerprint, QuotationCaller caller, CancellationToken cancellationToken)
    {
        var original = await db.Set<Order>().AsNoTracking()
            .Where(order => order.IdempotencyKey == idempotencyKey)
            .Select(order => new { order.Id, order.RequestFingerprint, order.CreatedByUserId })
            .SingleOrDefaultAsync(cancellationToken);
        if (original is null)
        {
            return null;
        }

        return original.CreatedByUserId == caller.UserId && original.RequestFingerprint == fingerprint
            ? await orders.GetAsync(original.Id, caller.CanSeePrices, cancellationToken)
            : AdministrationResult.Conflict<OrderResponse>(QuotationErrorCodes.IdempotencyKeyReused);
    }

    /// <summary>SHA-256 of the conversion request (the quotation and the version the caller reviewed).</summary>
    private static string ConvertFingerprint(Guid id, uint version) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"quotation-convert|{id:N}|{version}"))));

    /// <summary>Locks the quotation row for the transaction (always first) and loads it tracked; null when it doesn't exist.</summary>
    private async Task<Quotation?> LockAsync(Guid id, bool includeItems, CancellationToken cancellationToken)
    {
        var locked = await db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM quotations.quotations WHERE "Id" = {id} FOR UPDATE""").ToListAsync(cancellationToken);
        if (locked.Count == 0)
        {
            return null;
        }

        var query = db.Set<Quotation>().AsQueryable();
        if (includeItems)
        {
            query = query.Include(row => row.Items);
        }

        return await query.SingleAsync(row => row.Id == id, cancellationToken);
    }

    /// <summary>The quotation for a repeated issue key, or 409 for a reused key; null when the key is new.</summary>
    private async Task<AdministrationResult<QuotationResponse>?> ReplayIssueAsync(Guid idempotencyKey, string fingerprint, QuotationCaller caller, CancellationToken cancellationToken)
    {
        var original = await db.Set<Quotation>().AsNoTracking()
            .Where(quotation => quotation.IssueIdempotencyKey == idempotencyKey)
            .Select(quotation => new { quotation.Id, quotation.IssueRequestFingerprint, quotation.IssuedByUserId })
            .SingleOrDefaultAsync(cancellationToken);
        if (original is null)
        {
            return null;
        }

        return original.IssuedByUserId == caller.UserId && original.IssueRequestFingerprint == fingerprint
            ? await GetAsync(original.Id, caller.CanSeePrices, cancellationToken)
            : AdministrationResult.Conflict<QuotationResponse>(QuotationErrorCodes.IdempotencyKeyReused);
    }

    /// <summary>409 <c>concurrency_conflict</c> for a stale version, 409 <c>quotation_not_editable</c> for a non-draft; null when allowed.</summary>
    private static AdministrationResult<QuotationResponse>? CheckEditable(Quotation quotation, uint version)
    {
        if (quotation.Version != version)
        {
            return AdministrationResult.Conflict<QuotationResponse>(AdministrationErrorCodes.ConcurrencyConflict);
        }

        return QuotationLifecycle.AllowsEdits(quotation.Status) ? null : AdministrationResult.Conflict<QuotationResponse>(QuotationErrorCodes.NotEditable);
    }

    /// <summary>Writes the quotation row with the client's version (always, so a stale version is a 409), audits real changes and commits.</summary>
    private async Task<AdministrationResult<QuotationResponse>> SaveEditAsync(
        IDbContextTransaction transaction,
        Quotation quotation,
        uint version,
        string action,
        Dictionary<string, object?> changes,
        bool includePrices,
        CancellationToken cancellationToken)
    {
        db.Entry(quotation).Property(row => row.Version).OriginalValue = version;
        db.Entry(quotation).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            quotation.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            audit.Add(action, AuditEntityTypes.Quotation, quotation.Id.ToString(), changes);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(quotation.Id, includePrices, cancellationToken);
    }

    private static QuotationItem? NewItem(
        string currency,
        int index,
        NormalizedLine line,
        IReadOnlyDictionary<Guid, ResolvedPrice> resolved,
        IReadOnlyDictionary<Guid, ProductSnapshot> snapshots,
        QuotationCaller caller,
        out AdministrationError? error)
    {
        var price = PriceResolver.Finalize(resolved[line.ProductId], line.UnitPrice, caller.CanOverridePrices, $"items[{index}].unitPrice");
        if (!price.Succeeded)
        {
            error = price.Error;
            return null;
        }

        var snapshot = price.Value!;
        var product = snapshots[line.ProductId];
        var item = new QuotationItem
        {
            Id = Guid.NewGuid(),
            Currency = currency,
            LineNumber = index + 1,
            ProductId = line.ProductId,
            ProductCode = product.Code,
            ProductName = product.Name,
            ProductUnit = product.Unit,
            Quantity = line.Quantity,
            Teeth = line.Teeth,
            Arch = line.Arch,
            Shade = line.Shade,
            StandardPrice = snapshot.StandardPrice,
            SuggestedPrice = snapshot.SuggestedPrice,
            UnitPrice = snapshot.FinalPrice,
            PriceSource = snapshot.Source,
        };
        if (!TrySetLineTotal(item))
        {
            error = new AdministrationError(AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, $"items[{index}].quantity", QuotationMessages.Total);
            return null;
        }

        error = null;
        return item;
    }

    private async Task<Dictionary<Guid, ProductSnapshot>> ProductSnapshotsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        var ids = productIds.Distinct().ToArray();
        return await db.Set<Product>().AsNoTracking()
            .Where(product => ids.Contains(product.Id))
            .ToDictionaryAsync(product => product.Id, product => new ProductSnapshot(product.Code, product.Name, product.Unit), cancellationToken);
    }

    private static Dictionary<string, object?> CreatedChanges(Quotation quotation, string? sourceOrderNumber)
    {
        var changes = new Dictionary<string, object?>
        {
            ["customerId"] = quotation.CustomerId,
            ["currency"] = quotation.Currency,
            ["itemCount"] = quotation.Items.Count,
            ["total"] = quotation.Total,
        };
        if (quotation.DentistId is { } dentistId)
        {
            changes["dentistId"] = dentistId;
        }

        if (quotation.SourceOrderId is { } orderId)
        {
            changes["sourceOrderId"] = orderId;
            changes["sourceOrderNumber"] = sourceOrderNumber;
        }

        return changes;
    }

    private static bool TrySetLineTotal(QuotationItem item)
    {
        item.LineTotal = Money.LineTotal(item.Currency, item.Quantity, item.UnitPrice);
        return Money.IsStorable(item.LineTotal);
    }

    private static bool TrySetTotal(Quotation quotation)
    {
        quotation.Total = Money.Total(quotation.Items.Select(item => item.LineTotal));
        return Money.IsStorable(quotation.Total);
    }

    private static NormalizedLine Normalize(QuotationItemRequest item)
    {
        var teeth = FdiTeeth.Normalize(item.Teeth);
        return new NormalizedLine(item.Id, item.ProductId, item.Quantity ?? teeth.Length, teeth, item.Arch, Clean(item.Shade), item.UnitPrice);
    }

    /// <summary>SHA-256 of the issue request (the quotation and the version the caller reviewed).</summary>
    private static string IssueFingerprint(Guid id, uint version) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"quotation-issue|{id:N}|{version}"))));

    private static AdministrationResult<QuotationResponse> Fail(AdministrationError error) => AdministrationResult.Fail<QuotationResponse>(error);

    private static QuotationResponse ToResponse(Quotation quotation, bool includePrices) => new(
        quotation.Id,
        quotation.Number,
        quotation.Status,
        new QuotationPartyReference(quotation.CustomerId, quotation.Customer!.Name),
        quotation.Dentist is { } dentist ? new QuotationPartyReference(dentist.Id, dentist.FullName) : null,
        quotation.PatientReference,
        quotation.SourceOrder is { } order ? new QuotationOrderReference(order.Id, order.Number) : null,
        quotation.Currency,
        quotation.IssueDate,
        quotation.ValidUntil,
        quotation.Notes,
        [.. quotation.Items.OrderBy(item => item.LineNumber).Select(item => ToResponse(item, includePrices))],
        includePrices ? Currencies.AtScale(quotation.Currency, quotation.Total) : null,
        quotation.CreatedAt,
        quotation.UpdatedAt,
        quotation.IssuedAt,
        quotation.Version);

    private static QuotationItemResponse ToResponse(QuotationItem item, bool includePrices) => new(
        item.Id,
        item.LineNumber,
        item.ProductId,
        item.ProductCode,
        item.ProductName,
        item.ProductUnit,
        item.Quantity,
        item.Teeth,
        item.Arch,
        item.Shade,
        includePrices
            ? new QuotationItemPrices(
                AtScale(item.Currency, item.StandardPrice),
                AtScale(item.Currency, item.SuggestedPrice),
                Currencies.AtScale(item.Currency, item.UnitPrice),
                item.PriceSource,
                Currencies.AtScale(item.Currency, item.LineTotal))
            : null);

    private static decimal? AtScale(string currency, decimal? amount) => amount is { } value ? Currencies.AtScale(currency, value) : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record NormalizedLine(Guid? Id, Guid ProductId, int Quantity, int[] Teeth, string? Arch, string? Shade, decimal? UnitPrice);

    private sealed record ProductSnapshot(string Code, string Name, string Unit);
}
