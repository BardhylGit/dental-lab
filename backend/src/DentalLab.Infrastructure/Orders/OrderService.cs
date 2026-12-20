using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Application.Catalog;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Application.Orders;
using DentalLab.Domain.Billing;
using DentalLab.Domain.Catalog;
using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using DentalLab.Domain.Orders;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Identity;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DentalLab.Infrastructure.Orders;

/// <summary>
/// Orders (T15): idempotent creation with number allocation, eligibility checks and price snapshots in
/// one transaction; editing of details, lines and assignments with optimistic concurrency; listing and
/// reading with amounts only for callers who may see prices. Status transitions (T16) follow
/// <see cref="OrderLifecycle"/>, which also decides which edits a status allows.
/// </summary>
/// <remarks>
/// <para>Every change and its audit entry are saved by one <c>SaveChanges</c> inside one transaction.
/// Each edit writes the order row with the client's <c>version</c> as the expected <c>xmin</c>, so a
/// stale version is a 409 <c>concurrency_conflict</c> even when nothing changed (raised by EF Core and
/// mapped by the API); only real changes are audited.</para>
/// <para>Eligibility rows are read <c>FOR SHARE</c> inside the transaction, always in the order customer,
/// dentist, products (by id), users (by id): a concurrent deactivation or deletion waits for the order
/// instead of slipping in between the check and the insert, and concurrent orders never deadlock on
/// them.</para>
/// <para>The patient reference is never logged, audited (only "changed") or echoed in an error.</para>
/// <para>Orders on an active issued invoice (T23, D005) allow only <c>Ready → Delivered</c>: rework,
/// reopening, cancellation and line edits are 409 <c>order_invoiced</c>. The check runs before the change
/// and again after the order row was written, before the commit: invoice issuance locks the order rows
/// until it commits, so a change that waited for that lock sees the new invoice link and rolls back.</para>
/// </remarks>
public sealed class OrderService(
    DentalLabDbContext db,
    AuditLog audit,
    CustomerService customers,
    CatalogService catalog,
    UserAdministrationService users,
    PriceResolver prices,
    DocumentNumberAllocator numbers,
    Billing.InvoiceOrderLinks invoiceLinks,
    TimeProvider timeProvider)
{
    private const string IdempotencyIndexName = "IX_orders_IdempotencyKey";

    private static readonly JsonSerializerOptions FingerprintJson = new(JsonSerializerDefaults.Web);

    // ---- Reading ----------------------------------------------------------------------------------

    /// <summary>Orders, newest first, filtered server-side and paged. <see cref="OrderSummaryResponse.Total"/> only with <paramref name="includePrices"/>.</summary>
    public async Task<PagedResult<OrderSummaryResponse>> ListAsync(PageRequest paging, OrderListFilter filter, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Order>().AsNoTracking();
        if (filter.CustomerId is { } customerId)
        {
            query = query.Where(order => order.CustomerId == customerId);
        }

        if (filter.Status is { } status)
        {
            query = query.Where(order => order.Status == status);
        }

        if (filter.ExcludeCancelled)
        {
            query = query.Where(order => order.Status != OrderStatuses.Cancelled);
        }

        if (filter.AssigneeId is { } assigneeId)
        {
            query = query.Where(order => order.Assignments.Any(assignment => assignment.UserId == assigneeId));
        }

        // Due dates are business dates (date-only, Europe/Tirane): compared as dates, no time zone.
        if (filter.DueDateFrom is { } dueFrom)
        {
            query = query.Where(order => order.DueDate != null && order.DueDate >= dueFrom);
        }

        if (filter.DueDateTo is { } dueTo)
        {
            query = query.Where(order => order.DueDate != null && order.DueDate <= dueTo);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + CatalogService.EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(order =>
                EF.Functions.ILike(order.Number, pattern, @"\")
                || EF.Functions.ILike(order.Customer!.Name, pattern, @"\")
                || (order.PatientReference != null && EF.Functions.ILike(order.PatientReference, pattern, @"\")));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(order => order.CreatedAt)
            .ThenByDescending(order => order.Number)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(order => new
            {
                order.Id,
                order.Number,
                order.CustomerId,
                CustomerName = order.Customer!.Name,
                order.DentistId,
                DentistName = order.Dentist == null ? null : order.Dentist.FullName,
                order.PatientReference,
                order.ReceivedDate,
                order.DueDate,
                order.Currency,
                order.Status,
                ItemCount = order.Items.Count,
                order.Total,
                order.CreatedAt,
                Assignees = order.Assignments.Select(assignment => new { assignment.UserId, assignment.User!.FullName }).ToList(),
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(row => new OrderSummaryResponse(
            row.Id,
            row.Number,
            new OrderPartyReference(row.CustomerId, row.CustomerName),
            row.DentistId is { } dentistId ? new OrderPartyReference(dentistId, row.DentistName!) : null,
            row.PatientReference,
            row.ReceivedDate,
            row.DueDate,
            row.Currency,
            row.Status,
            row.ItemCount,
            includePrices ? Currencies.AtScale(row.Currency, row.Total) : null,
            row.CreatedAt,
            [.. row.Assignees.Select(assignee => new OrderPartyReference(assignee.UserId, assignee.FullName)).OrderBy(user => user.Name, StringComparer.Ordinal).ThenBy(user => user.Id)]))
            .ToList();

        return new PagedResult<OrderSummaryResponse>(items, paging.Page, paging.PageSize, total);
    }

    /// <summary>
    /// The prices new lines of these products would get now for the customer in the currency (T17), through
    /// <see cref="PriceResolver"/>. Read-only: nothing is stored, reserved, numbered or audited, and the
    /// order operations resolve again (authoritative). Unknown products are left out; the customer's own
    /// prices are shown only for the requested products.
    /// </summary>
    public async Task<IReadOnlyList<OrderPricePreviewItem>> PreviewPricesAsync(OrderPricePreviewQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var productIds = query.ProductIds ?? [];
        var resolved = await prices.ResolveAsync(query.CustomerId, query.Currency!, productIds, cancellationToken);
        return [.. productIds.Distinct()
            .Where(resolved.ContainsKey)
            .Select(productId => resolved[productId])
            .Select(price => new OrderPricePreviewItem(price.ProductId, price.StandardPrice, price.SuggestedPrice, price.Source))];
    }

    /// <summary>
    /// One order, always with the non-financial <see cref="OrderResponse.Invoiced"/> flag (on an active issued
    /// invoice, T25). With <paramref name="includeSourceQuotation"/> (callers with <c>Quotations.View</c>, T22)
    /// the response names the quotation it was converted from, with <paramref name="includeActiveInvoice"/>
    /// (callers with <c>Invoices.View</c>, T25) its active invoice (id and number only).
    /// </summary>
    public Task<AdministrationResult<OrderResponse>> GetAsync(Guid id, bool includePrices, CancellationToken cancellationToken) =>
        GetAsync(id, includePrices, includeSourceQuotation: false, includeActiveInvoice: false, cancellationToken);

    /// <inheritdoc cref="GetAsync(Guid, bool, CancellationToken)"/>
    public async Task<AdministrationResult<OrderResponse>> GetAsync(Guid id, bool includePrices, bool includeSourceQuotation, bool includeActiveInvoice, CancellationToken cancellationToken)
    {
        var order = await db.Set<Order>().AsNoTracking()
            .Include(row => row.Customer)
            .Include(row => row.Dentist)
            .Include(row => row.Items)
            .Include(row => row.Assignments).ThenInclude(assignment => assignment.User)
            .AsSplitQuery()
            .SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (order is null)
        {
            return AdministrationResult.NotFound<OrderResponse>();
        }

        var response = ToResponse(order, includePrices);
        if (includeSourceQuotation && order.SourceQuotationId is { } quotationId)
        {
            // A converted quotation is always issued, so it has a number (the reference never names a draft).
            var source = await db.Set<Quotations.Quotation>().AsNoTracking()
                .Where(quotation => quotation.Id == quotationId && quotation.Number != null)
                .Select(quotation => new OrderSourceQuotationReference(quotation.Id, quotation.Number!))
                .SingleOrDefaultAsync(cancellationToken);
            response = response with { SourceQuotation = source };
        }

        // One indexed read answers both: the flag for every order viewer, the reference only with Invoices.View.
        var activeInvoice = await invoiceLinks.ActiveInvoiceAsync(order.Id, cancellationToken);
        response = response with { Invoiced = activeInvoice is not null, ActiveInvoice = includeActiveInvoice ? activeInvoice : null };

        return AdministrationResult.Ok(response);
    }

    // ---- Creation ---------------------------------------------------------------------------------

    /// <summary>
    /// Creates a <see cref="OrderStatuses.Pending"/> order numbered <c>ORD-YYYY-NNNNN</c>, idempotently
    /// for <paramref name="idempotencyKey"/>: a retry of the same request by the same user returns the
    /// order created first (also when both arrive concurrently); the key with another request or user is
    /// 409 <c>idempotency_key_reused</c>. A failed attempt leaves nothing behind and consumes no number.
    /// </summary>
    /// <returns>
    /// The order; or 400 (validation, unknown customer/dentist/product/user, amount out of range), 403
    /// (<c>price_override_forbidden</c>, assignees without <c>Orders.Assign</c>), 409
    /// (<c>customer_inactive</c>, <c>dentist_inactive</c>, <c>product_inactive</c>, <c>assignee_inactive</c>,
    /// <c>price_missing</c>, <c>idempotency_key_reused</c>).
    /// </returns>
    public async Task<AdministrationResult<OrderResponse>> CreateAsync(Guid idempotencyKey, CreateOrderRequest request, OrderCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        var lines = request.Items.Select(Normalize).ToList();
        var assigneeIds = request.AssigneeIds ?? [];
        var fingerprint = Fingerprint(request, lines);

        if (await ReplayAsync(idempotencyKey, fingerprint, caller, cancellationToken) is { } replay)
        {
            return replay;
        }

        if (assigneeIds.Count > 0 && !caller.CanAssign)
        {
            return AdministrationResult.Fail<OrderResponse>(new AdministrationError(AdministrationFailure.Forbidden, "forbidden"));
        }

        var receivedDate = request.ReceivedDate ?? BusinessCalendar.Today(timeProvider);
        if (request.DueDate is { } dueDate && dueDate < receivedDate)
        {
            return AdministrationResult.Invalid<OrderResponse>("dueDate", OrderMessages.Dates);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Eligibility, locked until commit (customer → dentist → products → users).
        var usable = await customers.CheckUsableForNewDocumentAsync(request.CustomerId, request.DentistId, cancellationToken);
        if (!usable.Succeeded)
        {
            return Failed<OrderResponse>(usable);
        }

        var productIds = lines.Select(line => line.ProductId).ToList();
        var productsUsable = await catalog.CheckUsableForNewDocumentAsync(productIds, index => $"items[{index}].productId", cancellationToken);
        if (!productsUsable.Succeeded)
        {
            return Failed<OrderResponse>(productsUsable);
        }

        if (await CheckNewAssigneesAsync(assigneeIds, cancellationToken) is { } assigneeError)
        {
            return Failed<OrderResponse>(assigneeError);
        }

        // Prices: resolved now in the order's currency, never taken from the client (except an authorized manual price).
        var resolved = await prices.ResolveAsync(request.CustomerId, request.Currency, productIds, cancellationToken);
        var snapshots = await ProductSnapshotsAsync(productIds, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var order = new Order
        {
            Id = Guid.NewGuid(),
            CustomerId = request.CustomerId,
            DentistId = request.DentistId,
            PatientReference = Clean(request.PatientReference),
            ReceivedDate = receivedDate,
            DueDate = request.DueDate,
            Notes = Clean(request.Notes),
            Currency = request.Currency,
            Status = OrderStatuses.Initial,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByUserId = caller.UserId,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = fingerprint,
        };

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var price = PriceResolver.Finalize(resolved[line.ProductId], line.UnitPrice, caller.CanOverridePrices, $"items[{index}].unitPrice");
            if (!price.Succeeded)
            {
                return Failed<OrderResponse>(price);
            }

            var snapshot = price.Value!;
            var product = snapshots[line.ProductId];
            var item = new OrderItem
            {
                Id = Guid.NewGuid(),
                Currency = order.Currency,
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
                return AdministrationResult.Invalid<OrderResponse>($"items[{index}].quantity", OrderMessages.Total);
            }

            order.Items.Add(item);
        }

        if (!TrySetTotal(order))
        {
            return AdministrationResult.Invalid<OrderResponse>("items", OrderMessages.Total);
        }

        order.Assignments.AddRange(assigneeIds.Select(userId => new OrderAssignment { UserId = userId, AssignedAt = now }));

        // The number comes last: everything before can still fail without touching the sequence.
        order.Number = await numbers.AllocateAsync(DocumentTypes.Order, cancellationToken);
        db.Add(order);

        var changes = new Dictionary<string, object?>
        {
            ["number"] = order.Number,
            ["customerId"] = order.CustomerId,
            ["currency"] = order.Currency,
            ["itemCount"] = order.Items.Count,
            ["assigneeCount"] = order.Assignments.Count,
            ["total"] = order.Total,
        };
        if (order.DentistId is { } dentistId)
        {
            changes["dentistId"] = dentistId;
        }

        audit.Add(AuditActions.OrderCreated, AuditEntityTypes.Order, order.Id.ToString(), changes);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: IdempotencyIndexName })
        {
            // A concurrent request with the same key committed first: roll back (releasing the number) and replay it.
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await ReplayAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                ?? throw new InvalidOperationException("The idempotency key was taken, but no order with it exists.");
        }

        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(order.Id, caller.CanSeePrices, cancellationToken);
    }

    /// <summary>
    /// Adds a <see cref="OrderStatuses.Pending"/> order converted from an issued quotation (T21) to the
    /// caller's open transaction, which has already locked the quotation and checked the customer, dentist
    /// and products. The lines copy the quotation's product and price snapshots unchanged (never repriced,
    /// no override needed: they were authorized when the quotation was priced); <see cref="Money"/> only
    /// verifies them. The received date is today (Europe/Tirane), as for a new order without one; there is
    /// no due date, no notes and no assignment. The number comes last; the caller saves and commits, so a
    /// failure leaves nothing and consumes no number. Audited as <c>order.created</c> with the source quotation.
    /// </summary>
    /// <exception cref="InvalidOperationException">The stored snapshot violates the money invariants (never expected: the database checks them).</exception>
    public async Task<Order> AddConvertedFromQuotationAsync(ConvertedOrderSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var order = new Order
        {
            Id = Guid.NewGuid(),
            CustomerId = source.CustomerId,
            DentistId = source.DentistId,
            PatientReference = source.PatientReference,
            ReceivedDate = BusinessCalendar.Today(timeProvider),
            Currency = source.Currency,
            Status = OrderStatuses.Initial,
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByUserId = source.UserId,
            IdempotencyKey = source.IdempotencyKey,
            RequestFingerprint = source.RequestFingerprint,
            SourceQuotationId = source.QuotationId,
        };

        foreach (var line in source.Lines)
        {
            var item = new OrderItem
            {
                Id = Guid.NewGuid(),
                Currency = order.Currency,
                LineNumber = order.Items.Count + 1,
                ProductId = line.ProductId,
                ProductCode = line.ProductCode,
                ProductName = line.ProductName,
                ProductUnit = line.ProductUnit,
                Quantity = line.Quantity,
                Teeth = [.. line.Teeth],
                Arch = line.Arch,
                Shade = line.Shade,
                StandardPrice = line.StandardPrice,
                SuggestedPrice = line.SuggestedPrice,
                UnitPrice = line.UnitPrice,
                PriceSource = line.PriceSource,
            };
            if (!TrySetLineTotal(item) || item.LineTotal != line.LineTotal)
            {
                throw new InvalidOperationException("The quotation line total doesn't match its snapshot.");
            }

            order.Items.Add(item);
        }

        if (!TrySetTotal(order) || order.Total != source.Total)
        {
            throw new InvalidOperationException("The quotation total doesn't match its lines.");
        }

        order.Number = await numbers.AllocateAsync(DocumentTypes.Order, cancellationToken);
        db.Add(order);

        var changes = new Dictionary<string, object?>
        {
            ["number"] = order.Number,
            ["customerId"] = order.CustomerId,
            ["currency"] = order.Currency,
            ["itemCount"] = order.Items.Count,
            ["assigneeCount"] = 0,
            ["total"] = order.Total,
            ["sourceQuotationId"] = source.QuotationId,
            ["sourceQuotationNumber"] = source.QuotationNumber,
        };
        if (order.DentistId is { } dentistId)
        {
            changes["dentistId"] = dentistId;
        }

        audit.Add(AuditActions.OrderCreated, AuditEntityTypes.Order, order.Id.ToString(), changes);
        return order;
    }

    // ---- Editing ----------------------------------------------------------------------------------

    /// <summary>
    /// Replaces the non-financial details. A newly chosen dentist must be an active contact of the order's
    /// customer (an unchanged one may since have been deactivated). The customer and currency never change.
    /// </summary>
    public async Task<AdministrationResult<OrderResponse>> UpdateAsync(Guid id, UpdateOrderRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Set<Order>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (order is null)
        {
            return AdministrationResult.NotFound<OrderResponse>();
        }

        if (CheckEditable(order, request.Version, financial: false) is { } notEditable)
        {
            return notEditable;
        }

        db.Entry(order).Property(row => row.Version).OriginalValue = request.Version;

        var changes = new Dictionary<string, object?>();
        if (order.DentistId != request.DentistId)
        {
            if (request.DentistId is { } dentistId)
            {
                var usable = await customers.CheckDentistUsableAsync(order.CustomerId, dentistId, cancellationToken);
                if (!usable.Succeeded)
                {
                    return Failed<OrderResponse>(usable);
                }
            }

            changes["dentistId"] = AuditLog.Change(order.DentistId, request.DentistId);
            order.DentistId = request.DentistId;
        }

        if (order.ReceivedDate != request.ReceivedDate)
        {
            changes["receivedDate"] = AuditLog.Change(order.ReceivedDate, request.ReceivedDate);
            order.ReceivedDate = request.ReceivedDate;
        }

        if (order.DueDate != request.DueDate)
        {
            changes["dueDate"] = AuditLog.Change(order.DueDate, request.DueDate);
            order.DueDate = request.DueDate;
        }

        var notes = Clean(request.Notes);
        if (order.Notes != notes)
        {
            changes["notesChanged"] = true;
            order.Notes = notes;
        }

        // Personal data: recorded only as "changed", never as a value.
        var patientReference = Clean(request.PatientReference);
        if (order.PatientReference != patientReference)
        {
            changes["patientReferenceChanged"] = true;
            order.PatientReference = patientReference;
        }

        return await SaveEditAsync(transaction, order, AuditActions.OrderUpdated, changes, includePrices, guardInvoiced: false, cancellationToken);
    }

    /// <summary>
    /// Replaces the lines. Existing lines (by <c>id</c>) keep their product and price snapshot: their
    /// quantity, teeth, arch and shade may change, and a different unit price is an authorized manual
    /// price (<c>Prices.Override</c>). New lines need active products and are priced now (no automatic
    /// repricing of existing lines). Omitted lines are removed. Totals are recomputed by the server.
    /// </summary>
    public async Task<AdministrationResult<OrderResponse>> ReplaceItemsAsync(Guid id, ReplaceOrderItemsRequest request, OrderCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Set<Order>().Include(row => row.Items).SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (order is null)
        {
            return AdministrationResult.NotFound<OrderResponse>();
        }

        if (CheckEditable(order, request.Version, financial: true) is { } notEditable)
        {
            return notEditable;
        }

        // Financial values of an order on an active issued invoice are immutable (D005, D012).
        if (await invoiceLinks.IsActivelyInvoicedAsync(order.Id, cancellationToken))
        {
            return AdministrationResult.Conflict<OrderResponse>(OrderErrorCodes.Invoiced);
        }

        db.Entry(order).Property(row => row.Version).OriginalValue = request.Version;

        var lines = request.Items.Select(Normalize).ToList();
        var existing = order.Items.ToDictionary(item => item.Id);
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Id is { } lineId)
            {
                if (!existing.TryGetValue(lineId, out var current))
                {
                    return AdministrationResult.Invalid<OrderResponse>($"items[{index}].id", "The line doesn't belong to the order.");
                }

                if (current.ProductId != lines[index].ProductId)
                {
                    return AdministrationResult.Invalid<OrderResponse>($"items[{index}].productId", "The product of an existing line can't be changed; remove the line and add a new one.");
                }
            }
        }

        // New lines: active products (locked) and prices resolved now in the order's currency.
        var added = Enumerable.Range(0, lines.Count).Where(index => lines[index].Id is null).ToList();
        var addedProductIds = added.Select(index => lines[index].ProductId).ToList();
        var productsUsable = await catalog.CheckUsableForNewDocumentAsync(addedProductIds, position => $"items[{added[position]}].productId", cancellationToken);
        if (!productsUsable.Succeeded)
        {
            return Failed<OrderResponse>(productsUsable);
        }

        var resolved = await prices.ResolveAsync(order.CustomerId, order.Currency, addedProductIds, cancellationToken);
        var snapshots = await ProductSnapshotsAsync(addedProductIds, cancellationToken);

        var itemCountBefore = order.Items.Count;
        var totalBefore = order.Total;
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
                        return AdministrationResult.Fail<OrderResponse>(new AdministrationError(AdministrationFailure.Forbidden, PricingErrorCodes.PriceOverrideForbidden));
                    }

                    if (!Currencies.IsValidAmount(order.Currency, manual))
                    {
                        return AdministrationResult.Invalid<OrderResponse>($"items[{index}].unitPrice", PricingMessages.Amount);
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
                    return AdministrationResult.Invalid<OrderResponse>($"items[{index}].quantity", OrderMessages.Total);
                }
            }
            else
            {
                var price = PriceResolver.Finalize(resolved[line.ProductId], line.UnitPrice, caller.CanOverridePrices, $"items[{index}].unitPrice");
                if (!price.Succeeded)
                {
                    return Failed<OrderResponse>(price);
                }

                var snapshot = price.Value!;
                var product = snapshots[line.ProductId];
                var item = new OrderItem
                {
                    Id = Guid.NewGuid(),
                    Currency = order.Currency,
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
                    return AdministrationResult.Invalid<OrderResponse>($"items[{index}].quantity", OrderMessages.Total);
                }

                order.Items.Add(item);
                db.Add(item);
            }
        }

        var removed = order.Items.Where(item => existing.ContainsKey(item.Id) && !kept.Contains(item.Id)).ToList();
        foreach (var item in removed)
        {
            order.Items.Remove(item);
            db.Remove(item);
        }

        if (!TrySetTotal(order))
        {
            return AdministrationResult.Invalid<OrderResponse>("items", OrderMessages.Total);
        }

        var changes = new Dictionary<string, object?>();
        if (added.Count > 0 || removed.Count > 0 || changed > 0)
        {
            changes["number"] = order.Number;
            changes["currency"] = order.Currency;
            changes["itemCount"] = AuditLog.Change(itemCountBefore, order.Items.Count);
            changes["addedCount"] = added.Count;
            changes["removedCount"] = removed.Count;
            changes["changedCount"] = changed;
            changes["total"] = AuditLog.Change(totalBefore, order.Total);
        }

        return await SaveEditAsync(transaction, order, AuditActions.OrderItemsUpdated, changes, caller.CanSeePrices, guardInvoiced: true, cancellationToken);
    }

    /// <summary>
    /// Replaces the assigned employees. Newly assigned users must exist and be active (users without login
    /// included); an already assigned user who was deactivated since may stay.
    /// </summary>
    public async Task<AdministrationResult<OrderResponse>> UpdateAssignmentsAsync(Guid id, UpdateOrderAssignmentsRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Set<Order>().Include(row => row.Assignments).SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (order is null)
        {
            return AdministrationResult.NotFound<OrderResponse>();
        }

        if (CheckEditable(order, request.Version, financial: false) is { } notEditable)
        {
            return notEditable;
        }

        db.Entry(order).Property(row => row.Version).OriginalValue = request.Version;

        var current = order.Assignments.Select(assignment => assignment.UserId).ToHashSet();
        var added = request.AssigneeIds.Where(userId => !current.Contains(userId)).ToList();
        var removed = order.Assignments.Where(assignment => !request.AssigneeIds.Contains(assignment.UserId)).ToList();

        if (await CheckNewAssigneesAsync(added, cancellationToken) is { } assigneeError)
        {
            return Failed<OrderResponse>(assigneeError);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var userId in added)
        {
            var assignment = new OrderAssignment { OrderId = order.Id, UserId = userId, AssignedAt = now };
            order.Assignments.Add(assignment);
            db.Add(assignment);
        }

        foreach (var assignment in removed)
        {
            order.Assignments.Remove(assignment);
            db.Remove(assignment);
        }

        var changes = new Dictionary<string, object?>();
        if (added.Count > 0 || removed.Count > 0)
        {
            changes["number"] = order.Number;
            changes["added"] = added;
            changes["removed"] = removed.Select(assignment => assignment.UserId).ToList();
        }

        return await SaveEditAsync(transaction, order, AuditActions.OrderAssignmentsUpdated, changes, includePrices, guardInvoiced: false, cancellationToken);
    }

    // ---- Lifecycle (T16) --------------------------------------------------------------------------

    /// <summary>
    /// A work-progress transition (<c>Pending → InProgress → Ready → Delivered</c>, rework
    /// <c>Ready → InProgress</c>). Cancelling and reopening are separate operations with a reason.
    /// </summary>
    /// <returns>The order; 404; 409 <c>concurrency_conflict</c> (stale version) or <c>order_transition_not_allowed</c>.</returns>
    public Task<AdministrationResult<OrderResponse>> ChangeStatusAsync(Guid id, ChangeOrderStatusRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return TransitionAsync(id, OrderOperation.ChangeStatus, request.Status, null, request.Version, AuditActions.OrderStatusChanged, includePrices, cancellationToken);
    }

    /// <summary>Cancels a <c>Pending</c>, <c>InProgress</c> or <c>Ready</c> order (terminal). The order, its number and lines are kept.</summary>
    public Task<AdministrationResult<OrderResponse>> CancelAsync(Guid id, OrderReasonRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return TransitionAsync(id, OrderOperation.Cancel, OrderStatuses.Cancelled, request.Reason, request.Version, AuditActions.OrderCancelled, includePrices, cancellationToken);
    }

    /// <summary>Reopens a <c>Delivered</c> order to <c>Ready</c>, keeping its number and price snapshots.</summary>
    public Task<AdministrationResult<OrderResponse>> ReopenAsync(Guid id, OrderReasonRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return TransitionAsync(id, OrderOperation.Reopen, OrderStatuses.Ready, request.Reason, request.Version, AuditActions.OrderReopened, includePrices, cancellationToken);
    }

    /// <summary>
    /// The single path for status changes: the order row is written with the client's version as the
    /// expected <c>xmin</c>, so of two concurrent mutations based on the same version only one commits
    /// (the other is 409 <c>concurrency_conflict</c>), and the status and its audit entry commit together.
    /// Every rule comes from <see cref="OrderLifecycle"/>.
    /// </summary>
    private async Task<AdministrationResult<OrderResponse>> TransitionAsync(
        Guid id, OrderOperation operation, string target, string? reason, uint version, string action, bool includePrices, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await db.Set<Order>().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (order is null)
        {
            return AdministrationResult.NotFound<OrderResponse>();
        }

        if (order.Version != version)
        {
            return AdministrationResult.Conflict<OrderResponse>(AdministrationErrorCodes.ConcurrencyConflict);
        }

        if (!OrderLifecycle.IsAllowed(order.Status, target, operation))
        {
            return AdministrationResult.Conflict<OrderResponse>(OrderErrorCodes.TransitionNotAllowed);
        }

        // On an active issued invoice only Ready → Delivered remains (D005).
        var guardInvoiced = !InvoiceLifecycle.AllowsWhileInvoiced(order.Status, target, operation);
        if (guardInvoiced && await invoiceLinks.IsActivelyInvoicedAsync(order.Id, cancellationToken))
        {
            return AdministrationResult.Conflict<OrderResponse>(OrderErrorCodes.Invoiced);
        }

        var changes = new Dictionary<string, object?>
        {
            ["number"] = order.Number,
            ["status"] = AuditLog.Change(order.Status, target),
        };
        if (reason is not null)
        {
            changes["reason"] = reason.Trim();
        }

        db.Entry(order).Property(row => row.Version).OriginalValue = version;
        order.Status = target;
        return await SaveEditAsync(transaction, order, action, changes, includePrices, guardInvoiced, cancellationToken);
    }

    /// <summary>
    /// 409 <c>concurrency_conflict</c> for a stale version, 409 <c>order_not_editable</c> when the status
    /// doesn't allow the edit (financial: lines and amounts; otherwise details and assignments); null when allowed.
    /// The check reads the row at the client's version, and the save requires that version, so a concurrent
    /// transition can't slip between the check and the write.
    /// </summary>
    private static AdministrationResult<OrderResponse>? CheckEditable(Order order, uint version, bool financial)
    {
        if (order.Version != version)
        {
            return AdministrationResult.Conflict<OrderResponse>(AdministrationErrorCodes.ConcurrencyConflict);
        }

        var allowed = financial ? OrderLifecycle.AllowsFinancialEdits(order.Status) : OrderLifecycle.AllowsEdits(order.Status);
        return allowed ? null : AdministrationResult.Conflict<OrderResponse>(OrderErrorCodes.NotEditable);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    /// <summary>The order for a repeated key, or 409 for a reused key; null when the key is new.</summary>
    private async Task<AdministrationResult<OrderResponse>?> ReplayAsync(Guid idempotencyKey, string fingerprint, OrderCaller caller, CancellationToken cancellationToken)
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
            ? await GetAsync(original.Id, caller.CanSeePrices, cancellationToken)
            : AdministrationResult.Conflict<OrderResponse>(OrderErrorCodes.IdempotencyKeyReused);
    }

    /// <summary>Locks the users to be newly assigned; 400 on <c>assigneeIds</c> for an unknown user, 409 <c>assignee_inactive</c>.</summary>
    private async Task<AdministrationError?> CheckNewAssigneesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var active = await users.LockActiveStatesForAssignmentAsync(userIds, cancellationToken);
        if (userIds.Any(userId => !active.ContainsKey(userId)))
        {
            return new AdministrationError(AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, "assigneeIds", "Unknown user.");
        }

        return active.Values.All(isActive => isActive) ? null : new AdministrationError(AdministrationFailure.Conflict, OrderErrorCodes.AssigneeInactive);
    }

    private async Task<Dictionary<Guid, ProductSnapshot>> ProductSnapshotsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        var ids = productIds.Distinct().ToArray();
        return await db.Set<Product>().AsNoTracking()
            .Where(product => ids.Contains(product.Id))
            .ToDictionaryAsync(product => product.Id, product => new ProductSnapshot(product.Code, product.Name, product.Unit), cancellationToken);
    }

    /// <summary>
    /// Writes the order row with the client's version (always, so a stale version is a 409), audits real
    /// changes and commits. With <paramref name="guardInvoiced"/> the active-invoice check is repeated
    /// after the write: the row lock now held (an issuance holds it until its commit) makes the answer
    /// final, so an invoice issued while this change waited wins and the change rolls back (409 <c>order_invoiced</c>).
    /// </summary>
    private async Task<AdministrationResult<OrderResponse>> SaveEditAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        Order order,
        string action,
        Dictionary<string, object?> changes,
        bool includePrices,
        bool guardInvoiced,
        CancellationToken cancellationToken)
    {
        db.Entry(order).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            order.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            audit.Add(action, AuditEntityTypes.Order, order.Id.ToString(), changes);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (guardInvoiced && await invoiceLinks.IsActivelyInvoicedAsync(order.Id, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return AdministrationResult.Conflict<OrderResponse>(OrderErrorCodes.Invoiced);
        }

        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(order.Id, includePrices, cancellationToken);
    }

    private static bool TrySetLineTotal(OrderItem item)
    {
        item.LineTotal = Money.LineTotal(item.Currency, item.Quantity, item.UnitPrice);
        return Money.IsStorable(item.LineTotal);
    }

    private static bool TrySetTotal(Order order)
    {
        order.Total = Money.Total(order.Items.Select(item => item.LineTotal));
        return Money.IsStorable(order.Total);
    }

    /// <summary>A line as stored: trimmed text, sorted distinct teeth, the quantity defaulting to the number of teeth.</summary>
    private static NormalizedLine Normalize(OrderItemRequest item)
    {
        var teeth = FdiTeeth.Normalize(item.Teeth);
        return new NormalizedLine(item.Id, item.ProductId, item.Quantity ?? teeth.Length, teeth, item.Arch, Clean(item.Shade), item.UnitPrice);
    }

    /// <summary>
    /// SHA-256 of the normalized creation request (amounts without trailing zeros), so a retry matches
    /// its original and a different request with the same key doesn't. Kept only as a hash.
    /// </summary>
    private static string Fingerprint(CreateOrderRequest request, IReadOnlyList<NormalizedLine> lines)
    {
        var canonical = new
        {
            request.CustomerId,
            request.DentistId,
            request.Currency,
            PatientReference = Clean(request.PatientReference),
            request.ReceivedDate,
            request.DueDate,
            Notes = Clean(request.Notes),
            Items = lines.Select(line => new
            {
                line.ProductId,
                line.Quantity,
                line.Teeth,
                line.Arch,
                line.Shade,
                UnitPrice = line.UnitPrice?.ToString("0.############################", CultureInfo.InvariantCulture),
            }),
            AssigneeIds = (request.AssigneeIds ?? []).Order(),
        };
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, FingerprintJson)));
        return Convert.ToHexStringLower(bytes);
    }

    private static AdministrationResult<T> Failed<T>(AdministrationResult<Done> result) => AdministrationResult.Fail<T>(result.Error!);

    private static AdministrationResult<T> Failed<T>(AdministrationResult<PriceSnapshot> result) => AdministrationResult.Fail<T>(result.Error!);

    private static AdministrationResult<T> Failed<T>(AdministrationError error) => AdministrationResult.Fail<T>(error);

    private static OrderResponse ToResponse(Order order, bool includePrices) => new(
        order.Id,
        order.Number,
        new OrderPartyReference(order.CustomerId, order.Customer!.Name),
        order.Dentist is { } dentist ? new OrderPartyReference(dentist.Id, dentist.FullName) : null,
        order.PatientReference,
        order.ReceivedDate,
        order.DueDate,
        order.Notes,
        order.Currency,
        order.Status,
        [.. order.Items.OrderBy(item => item.LineNumber).Select(item => ToResponse(item, includePrices))],
        [.. order.Assignments.Select(assignment => new OrderPartyReference(assignment.UserId, assignment.User!.FullName)).OrderBy(user => user.Name, StringComparer.Ordinal).ThenBy(user => user.Id)],
        includePrices ? Currencies.AtScale(order.Currency, order.Total) : null,
        order.CreatedAt,
        order.UpdatedAt,
        order.Version);

    private static OrderItemResponse ToResponse(OrderItem item, bool includePrices) => new(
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
            ? new OrderItemPrices(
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

/// <summary>What an order converted from an issued quotation copies (T21), with the conversion's idempotency key.</summary>
public sealed record ConvertedOrderSource(
    Guid QuotationId,
    string QuotationNumber,
    Guid CustomerId,
    Guid? DentistId,
    string? PatientReference,
    string Currency,
    IReadOnlyList<ConvertedOrderLine> Lines,
    decimal Total,
    Guid UserId,
    Guid IdempotencyKey,
    string RequestFingerprint);

/// <summary>A quotation line as stored: product and price snapshots and the line total.</summary>
public sealed record ConvertedOrderLine(
    Guid ProductId,
    string ProductCode,
    string ProductName,
    string ProductUnit,
    int Quantity,
    IReadOnlyList<int> Teeth,
    string? Arch,
    string? Shade,
    decimal? StandardPrice,
    decimal? SuggestedPrice,
    decimal UnitPrice,
    string PriceSource,
    decimal LineTotal);
