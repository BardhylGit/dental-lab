using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DentalLab.Application.Audit;
using DentalLab.Application.Billing;
using DentalLab.Application.Catalog;
using DentalLab.Application.Common;
using DentalLab.Application.Documents;
using DentalLab.Application.Identity;
using DentalLab.Domain.Billing;
using DentalLab.Domain.Catalog;
using DentalLab.Domain.Common;
using DentalLab.Domain.Documents;
using DentalLab.Domain.Orders;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Catalog;
using DentalLab.Infrastructure.Customers;
using DentalLab.Infrastructure.Documents;
using DentalLab.Infrastructure.Orders;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace DentalLab.Infrastructure.Billing;

/// <summary>
/// Invoices (T23, D010, D012): direct drafts priced by the server, drafts of whole <c>Ready</c>/<c>Delivered</c>
/// orders copying their stored snapshots (one order or several of one customer and currency), draft
/// editing with optimistic concurrency, and idempotent issuance (order revalidation and links, number,
/// issue date, PDF snapshot, audit in one transaction; the PDF is generated after the commit). Drafts
/// reserve nothing; issued invoices are immutable; nothing is deleted. Cancellation is T24.
/// </summary>
/// <remarks>
/// <para>Lock order: the invoice row (<c>FOR UPDATE</c>), then the selected order rows by id (<c>FOR UPDATE</c>
/// at issuance, <c>FOR SHARE</c> when copying into a draft), then customer, dentist and products
/// (<c>FOR SHARE</c>). Order mutations lock only their own order row, so the orders are always taken in
/// one direction and by id: no deadlock between grouped issuances or with order edits.</para>
/// <para>An order is on at most one active issued invoice: issuance checks the links under the order
/// locks, and the partial unique index <see cref="InvoiceOrderConfiguration.ActiveOrderIndexName"/> is the
/// database guarantee (the links follow the invoice status through a cascading foreign key).</para>
/// <para>The patient reference is never logged, audited (only "changed") or echoed in an error.</para>
/// </remarks>
public sealed class InvoiceService(
    DentalLabDbContext db,
    AuditLog audit,
    CustomerService customers,
    CatalogService catalog,
    PriceResolver prices,
    DocumentNumberAllocator numbers,
    DocumentPdfService pdfs,
    PaymentService payments,
    TimeProvider timeProvider)
{
    private const string IssueIdempotencyIndexName = "IX_invoices_IssueIdempotencyKey";

    // ---- Reading ----------------------------------------------------------------------------------

    /// <summary>
    /// The prices new direct invoice lines of these products would get now (T25 invoice editor): the same
    /// read-only answer as the order and quotation previews (<see cref="PriceResolver"/>: customer price →
    /// standard price in the currency → missing; never another currency). Nothing is stored, reserved,
    /// numbered or audited; creating or editing the draft prices again (authoritative).
    /// </summary>
    public async Task<IReadOnlyList<Application.Orders.OrderPricePreviewItem>> PreviewPricesAsync(Application.Orders.OrderPricePreviewQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var productIds = query.ProductIds ?? [];
        var resolved = await prices.ResolveAsync(query.CustomerId, query.Currency!, productIds, cancellationToken);
        return [.. productIds.Distinct()
            .Where(resolved.ContainsKey)
            .Select(productId => resolved[productId])
            .Select(price => new Application.Orders.OrderPricePreviewItem(price.ProductId, price.StandardPrice, price.SuggestedPrice, price.Source))];
    }

    /// <summary>
    /// Invoices, newest first, filtered server-side and paged. <see cref="InvoiceSummaryResponse.Total"/> only with
    /// <paramref name="includePrices"/>; the derived payment state of issued invoices (T26) only with <paramref name="includePayments"/>.
    /// </summary>
    public async Task<PagedResult<InvoiceSummaryResponse>> ListAsync(PageRequest paging, InvoiceListFilter filter, bool includePrices, CancellationToken cancellationToken, bool includePayments = false)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Invoice>().AsNoTracking();
        if (filter.CustomerId is { } customerId)
        {
            query = query.Where(invoice => invoice.CustomerId == customerId);
        }

        if (filter.Status is { } status)
        {
            query = query.Where(invoice => invoice.Status == status);
        }

        if (filter.Currency is { } currency)
        {
            query = query.Where(invoice => invoice.Currency == currency);
        }

        if (filter.Kind is { } kind)
        {
            query = query.Where(invoice => invoice.Kind == kind);
        }

        if (filter.OrderId is { } orderId)
        {
            query = query.Where(invoice => invoice.Orders.Any(link => link.OrderId == orderId));
        }

        if (filter.IssueDateFrom is { } from)
        {
            query = query.Where(invoice => invoice.IssueDate != null && invoice.IssueDate >= from);
        }

        if (filter.IssueDateTo is { } to)
        {
            query = query.Where(invoice => invoice.IssueDate != null && invoice.IssueDate <= to);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + CatalogService.EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(invoice =>
                (invoice.Number != null && EF.Functions.ILike(invoice.Number, pattern, @"\"))
                || EF.Functions.ILike(invoice.Customer!.Name, pattern, @"\"));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(invoice => invoice.CreatedAt)
            .ThenByDescending(invoice => invoice.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(invoice => new
            {
                invoice.Id,
                invoice.Number,
                invoice.Status,
                invoice.Kind,
                invoice.CustomerId,
                CustomerName = invoice.Customer!.Name,
                invoice.Currency,
                invoice.IssueDate,
                OrderCount = invoice.Orders.Count,
                ItemCount = invoice.Items.Count,
                invoice.Total,
                invoice.CreatedAt,
            })
            .ToListAsync(cancellationToken);

        var paid = includePayments
            ? await payments.PaidAmountsAsync([.. rows.Where(row => row.Status == InvoiceStatuses.Issued).Select(row => row.Id)], cancellationToken)
            : [];
        var items = rows.Select(row => new InvoiceSummaryResponse(
            row.Id,
            row.Number,
            row.Status,
            row.Kind,
            new InvoicePartyReference(row.CustomerId, row.CustomerName),
            row.Currency,
            row.IssueDate,
            row.OrderCount,
            row.ItemCount,
            includePrices ? Currencies.AtScale(row.Currency, row.Total) : null,
            row.CreatedAt)
        {
            Payment = includePayments && row.Status == InvoiceStatuses.Issued
                ? PaymentService.State(row.Currency, row.Total, paid.GetValueOrDefault(row.Id), includePrices)
                : null,
        })
            .ToList();

        return new PagedResult<InvoiceSummaryResponse>(items, paging.Page, paging.PageSize, total);
    }

    /// <summary>
    /// Orders that can be invoiced now (advisory, for selecting orders): <c>Ready</c> or <c>Delivered</c> and
    /// not on an active issued invoice, oldest received first, filtered and paged in one query. Orders on
    /// drafts are included (drafts reserve nothing). Issuance checks everything again.
    /// </summary>
    public async Task<PagedResult<EligibleOrderResponse>> ListEligibleOrdersAsync(PageRequest paging, EligibleOrderFilter filter, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<Order>().AsNoTracking()
            .Where(order => order.Status == OrderStatuses.Ready || order.Status == OrderStatuses.Delivered)
            .Where(order => !db.Set<InvoiceOrder>().Any(link => link.OrderId == order.Id && link.InvoiceStatus == InvoiceStatuses.Issued));
        if (filter.CustomerId is { } customerId)
        {
            query = query.Where(order => order.CustomerId == customerId);
        }

        if (filter.Currency is { } currency)
        {
            query = query.Where(order => order.Currency == currency);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var pattern = "%" + CatalogService.EscapeLike(filter.Search.Trim()) + "%";
            query = query.Where(order => EF.Functions.ILike(order.Number, pattern, @"\"));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(order => order.ReceivedDate)
            .ThenBy(order => order.Number)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(order => new
            {
                order.Id,
                order.Number,
                order.CustomerId,
                CustomerName = order.Customer!.Name,
                order.Status,
                order.ReceivedDate,
                order.Currency,
                ItemCount = order.Items.Count,
                order.Total,
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(row => new EligibleOrderResponse(
            row.Id,
            row.Number,
            new InvoicePartyReference(row.CustomerId, row.CustomerName),
            row.Status,
            row.ReceivedDate,
            row.Currency,
            row.ItemCount,
            includePrices ? Currencies.AtScale(row.Currency, row.Total) : null))
            .ToList();

        return new PagedResult<EligibleOrderResponse>(items, paging.Page, paging.PageSize, total);
    }

    /// <summary>The invoice; with <paramref name="includePayments"/> (T26, <c>Payments.View</c>) an issued invoice also carries its derived payment state.</summary>
    public async Task<AdministrationResult<InvoiceResponse>> GetAsync(Guid id, bool includePrices, CancellationToken cancellationToken, bool includePayments = false)
    {
        var invoice = await db.Set<Invoice>().AsNoTracking()
            .Include(row => row.Customer)
            .Include(row => row.Dentist)
            .Include(row => row.Items)
            .Include(row => row.Orders).ThenInclude(link => link.Order)
            .AsSplitQuery()
            .SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        if (invoice is null)
        {
            return AdministrationResult.NotFound<InvoiceResponse>();
        }

        var response = ToResponse(invoice, includePrices);
        if (includePayments && invoice.Status == InvoiceStatuses.Issued)
        {
            var paid = await payments.PaidAmountsAsync([invoice.Id], cancellationToken);
            response = response with { Payment = PaymentService.State(invoice.Currency, invoice.Total, paid.GetValueOrDefault(invoice.Id), includePrices) };
        }

        return AdministrationResult.Ok(response);
    }

    // ---- Creation ---------------------------------------------------------------------------------

    /// <summary>
    /// Creates a direct draft (no order). Customer, dentist and products are checked (locked until commit)
    /// and every line is priced now through <see cref="PriceResolver"/> in the invoice currency; a manual
    /// price needs <c>Prices.Override</c>. Drafts consume no number.
    /// </summary>
    /// <returns>The draft; or 400, 403 <c>price_override_forbidden</c>, 409 <c>customer_inactive</c>, <c>dentist_inactive</c>, <c>product_inactive</c>, <c>price_missing</c>.</returns>
    public async Task<AdministrationResult<InvoiceResponse>> CreateAsync(CreateInvoiceRequest request, InvoiceCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var usable = await customers.CheckUsableForNewDocumentAsync(request.CustomerId, request.DentistId, cancellationToken);
        if (!usable.Succeeded)
        {
            return Fail(usable.Error!);
        }

        var productIds = request.Items.Select(line => line.ProductId).ToList();
        var productsUsable = await catalog.CheckUsableForNewDocumentAsync(productIds, index => $"items[{index}].productId", cancellationToken);
        if (!productsUsable.Succeeded)
        {
            return Fail(productsUsable.Error!);
        }

        var resolved = await prices.ResolveAsync(request.CustomerId, request.Currency, productIds, cancellationToken);
        var snapshots = await ProductSnapshotsAsync(productIds, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var invoice = new Invoice
        {
            Id = Guid.NewGuid(),
            Kind = InvoiceKinds.Direct,
            CustomerId = request.CustomerId,
            DentistId = request.DentistId,
            PatientReference = Clean(request.PatientReference),
            Currency = request.Currency,
            Status = InvoiceStatuses.Draft,
            Notes = Clean(request.Notes),
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByUserId = caller.UserId,
        };

        for (var index = 0; index < request.Items.Count; index++)
        {
            var item = NewDirectItem(invoice.Currency, index, request.Items[index], resolved, snapshots, caller, out var error);
            if (item is null)
            {
                return Fail(error!);
            }

            invoice.Items.Add(item);
        }

        if (!TrySetTotal(invoice))
        {
            return AdministrationResult.Invalid<InvoiceResponse>("items", InvoiceMessages.Total);
        }

        db.Add(invoice);
        audit.Add(AuditActions.InvoiceCreated, AuditEntityTypes.Invoice, invoice.Id.ToString(), CreatedChanges(invoice, []));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(invoice.Id, caller.CanSeePrices, cancellationToken);
    }

    /// <summary>
    /// Creates a draft invoicing whole orders (D012): one order (individual) or several (consolidated). The
    /// orders must exist, be <c>Ready</c> or <c>Delivered</c>, share one customer and one currency and not be
    /// on an active issued invoice; the customer must be usable for a new document. Every order line is
    /// copied with its stored product and price snapshot (never repriced; a copied manual price needs no
    /// <c>Prices.Override</c>; products are historical data, so their current status doesn't matter). The
    /// orders are only read and not reserved: other drafts may select them too.
    /// </summary>
    /// <returns>The draft; or 400 on <c>orderIds[i]</c> for an unknown order, 409 <c>invoice_order_not_eligible</c>, <c>invoice_orders_mismatch</c>, <c>invoice_order_already_invoiced</c>, <c>customer_inactive</c>.</returns>
    public async Task<AdministrationResult<InvoiceResponse>> CreateFromOrdersAsync(CreateInvoiceFromOrdersRequest request, InvoiceCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var (orders, error) = await SelectOrdersAsync(request.OrderIds, expectedCustomerId: null, expectedCurrency: null, cancellationToken);
        if (error is not null)
        {
            return Fail(error);
        }

        var usable = await customers.CheckUsableForNewDocumentAsync(orders![0].CustomerId, null, cancellationToken);
        if (!usable.Succeeded)
        {
            return Fail(usable.Error!);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var invoice = new Invoice
        {
            Id = Guid.NewGuid(),
            Kind = InvoiceKinds.Orders,
            CustomerId = orders[0].CustomerId,
            Currency = orders[0].Currency,
            Status = InvoiceStatuses.Draft,
            Notes = Clean(request.Notes),
            CreatedAt = now,
            UpdatedAt = now,
            CreatedByUserId = caller.UserId,
        };

        AddOrders(invoice, orders);
        if (!TrySetTotal(invoice))
        {
            return AdministrationResult.Invalid<InvoiceResponse>("orderIds", InvoiceMessages.Total);
        }

        db.Add(invoice);
        audit.Add(AuditActions.InvoiceCreated, AuditEntityTypes.Invoice, invoice.Id.ToString(), CreatedChanges(invoice, orders));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(invoice.Id, caller.CanSeePrices, cancellationToken);
    }

    // ---- Draft editing ----------------------------------------------------------------------------

    /// <summary>
    /// Replaces the non-financial details of a draft: notes; on a direct invoice also the dentist (a newly
    /// chosen one must be an active contact of the customer) and the patient reference.
    /// </summary>
    public async Task<AdministrationResult<InvoiceResponse>> UpdateAsync(Guid id, UpdateInvoiceRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invoice = await LockAsync(id, cancellationToken);
        if (invoice is null)
        {
            return AdministrationResult.NotFound<InvoiceResponse>();
        }

        if (CheckEditable(invoice, request.Version) is { } notEditable)
        {
            return notEditable;
        }

        var patientReference = Clean(request.PatientReference);
        if (invoice.Kind == InvoiceKinds.Orders)
        {
            if (request.DentistId is not null)
            {
                return AdministrationResult.Invalid<InvoiceResponse>("dentistId", InvoiceMessages.DirectOnly);
            }

            if (patientReference is not null)
            {
                return AdministrationResult.Invalid<InvoiceResponse>("patientReference", InvoiceMessages.DirectOnly);
            }
        }

        var changes = new Dictionary<string, object?>();
        if (invoice.DentistId != request.DentistId)
        {
            if (request.DentistId is { } dentistId)
            {
                var usable = await customers.CheckDentistUsableAsync(invoice.CustomerId, dentistId, cancellationToken);
                if (!usable.Succeeded)
                {
                    return Fail(usable.Error!);
                }
            }

            changes["dentistId"] = AuditLog.Change(invoice.DentistId, request.DentistId);
            invoice.DentistId = request.DentistId;
        }

        var notes = Clean(request.Notes);
        if (invoice.Notes != notes)
        {
            changes["notesChanged"] = true;
            invoice.Notes = notes;
        }

        if (invoice.PatientReference != patientReference)
        {
            changes["patientReferenceChanged"] = true;
            invoice.PatientReference = patientReference;
        }

        return await SaveEditAsync(transaction, invoice, request.Version, AuditActions.InvoiceUpdated, changes, includePrices, cancellationToken);
    }

    /// <summary>
    /// Replaces the lines of a direct draft. Existing lines (by <c>id</c>) keep their product and price
    /// snapshot (never repriced): the quantity may change, and a different unit price is an authorized
    /// manual price (<c>Prices.Override</c>). New lines need active products and are priced now. Omitted
    /// lines are removed. Totals are recomputed by the server.
    /// </summary>
    /// <returns>The draft; 404; 400; 403 <c>price_override_forbidden</c>; 409 <c>concurrency_conflict</c>, <c>invoice_not_editable</c>, <c>invoice_kind_mismatch</c> (an order invoice), <c>product_inactive</c>, <c>price_missing</c>.</returns>
    public async Task<AdministrationResult<InvoiceResponse>> ReplaceItemsAsync(Guid id, ReplaceInvoiceItemsRequest request, InvoiceCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invoice = await LockAsync(id, cancellationToken);
        if (invoice is null)
        {
            return AdministrationResult.NotFound<InvoiceResponse>();
        }

        if (CheckEditable(invoice, request.Version) is { } notEditable)
        {
            return notEditable;
        }

        // Lines copied from orders are never edited on the invoice (D010).
        if (invoice.Kind != InvoiceKinds.Direct)
        {
            return AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.KindMismatch);
        }

        var lines = request.Items;
        var existing = invoice.Items.ToDictionary(item => item.Id);
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Id is { } lineId)
            {
                if (!existing.TryGetValue(lineId, out var current))
                {
                    return AdministrationResult.Invalid<InvoiceResponse>($"items[{index}].id", "The line doesn't belong to the invoice.");
                }

                if (current.ProductId != lines[index].ProductId)
                {
                    return AdministrationResult.Invalid<InvoiceResponse>($"items[{index}].productId", "The product of an existing line can't be changed; remove the line and add a new one.");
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

        var resolved = await prices.ResolveAsync(invoice.CustomerId, invoice.Currency, addedProductIds, cancellationToken);
        var snapshots = await ProductSnapshotsAsync(addedProductIds, cancellationToken);

        var itemCountBefore = invoice.Items.Count;
        var totalBefore = invoice.Total;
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

                    if (!Currencies.IsValidAmount(invoice.Currency, manual))
                    {
                        return AdministrationResult.Invalid<InvoiceResponse>($"items[{index}].unitPrice", PricingMessages.Amount);
                    }

                    unitPrice = manual;
                    source = PriceSources.Manual;
                }

                if (item.LineNumber == index + 1 && item.Quantity == line.Quantity && item.UnitPrice == unitPrice && item.PriceSource == source)
                {
                    continue;
                }

                changed++;
                item.LineNumber = index + 1;
                item.Quantity = line.Quantity;
                item.UnitPrice = unitPrice;
                item.PriceSource = source;
                if (!TrySetLineTotal(item))
                {
                    return AdministrationResult.Invalid<InvoiceResponse>($"items[{index}].quantity", InvoiceMessages.Total);
                }
            }
            else
            {
                var item = NewDirectItem(invoice.Currency, index, line, resolved, snapshots, caller, out var error);
                if (item is null)
                {
                    return Fail(error!);
                }

                item.InvoiceId = invoice.Id;
                invoice.Items.Add(item);
                db.Add(item);
            }
        }

        var removed = invoice.Items.Where(item => existing.ContainsKey(item.Id) && !kept.Contains(item.Id)).ToList();
        foreach (var item in removed)
        {
            invoice.Items.Remove(item);
            db.Remove(item);
        }

        if (!TrySetTotal(invoice))
        {
            return AdministrationResult.Invalid<InvoiceResponse>("items", InvoiceMessages.Total);
        }

        var changes = new Dictionary<string, object?>();
        if (added.Count > 0 || removed.Count > 0 || changed > 0)
        {
            changes["currency"] = invoice.Currency;
            changes["itemCount"] = AuditLog.Change(itemCountBefore, invoice.Items.Count);
            changes["addedCount"] = added.Count;
            changes["removedCount"] = removed.Count;
            changes["changedCount"] = changed;
            changes["total"] = AuditLog.Change(totalBefore, invoice.Total);
        }

        return await SaveEditAsync(transaction, invoice, request.Version, AuditActions.InvoiceItemsUpdated, changes, caller.CanSeePrices, cancellationToken);
    }

    /// <summary>
    /// Replaces the orders of an order draft. The same rules as creation apply to every listed order, and
    /// the orders must keep the invoice's customer and currency. Every listed order is copied again from
    /// its current state, so sending the unchanged list refreshes a draft whose orders changed (the
    /// recovery after 409 <c>invoice_billing_data_changed</c>).
    /// </summary>
    /// <returns>The draft; 404; 400 on <c>orderIds[i]</c>; 409 <c>concurrency_conflict</c>, <c>invoice_not_editable</c>, <c>invoice_kind_mismatch</c> (a direct invoice), <c>invoice_order_not_eligible</c>, <c>invoice_orders_mismatch</c>, <c>invoice_order_already_invoiced</c>.</returns>
    public async Task<AdministrationResult<InvoiceResponse>> ReplaceOrdersAsync(Guid id, ReplaceInvoiceOrdersRequest request, InvoiceCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invoice = await LockAsync(id, cancellationToken);
        if (invoice is null)
        {
            return AdministrationResult.NotFound<InvoiceResponse>();
        }

        if (CheckEditable(invoice, request.Version) is { } notEditable)
        {
            return notEditable;
        }

        if (invoice.Kind != InvoiceKinds.Orders)
        {
            return AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.KindMismatch);
        }

        var (orders, error) = await SelectOrdersAsync(request.OrderIds, invoice.CustomerId, invoice.Currency, cancellationToken);
        if (error is not null)
        {
            return Fail(error);
        }

        var orderCountBefore = invoice.Orders.Count;
        var itemCountBefore = invoice.Items.Count;
        var totalBefore = invoice.Total;

        // Every line is copied again; links of orders still selected stay (their rows never change).
        foreach (var item in invoice.Items.ToList())
        {
            invoice.Items.Remove(item);
            db.Remove(item);
        }

        var selected = orders!.Select(order => order.Id).ToHashSet();
        foreach (var link in invoice.Orders.Where(link => !selected.Contains(link.OrderId)).ToList())
        {
            invoice.Orders.Remove(link);
            db.Remove(link);
        }

        AddOrders(invoice, orders!);
        foreach (var item in invoice.Items)
        {
            db.Add(item);
        }

        foreach (var link in invoice.Orders.Where(link => db.Entry(link).State == EntityState.Detached))
        {
            db.Add(link);
        }

        if (!TrySetTotal(invoice))
        {
            return AdministrationResult.Invalid<InvoiceResponse>("orderIds", InvoiceMessages.Total);
        }

        var changes = new Dictionary<string, object?>
        {
            ["currency"] = invoice.Currency,
            ["orderCount"] = AuditLog.Change(orderCountBefore, invoice.Orders.Count),
            ["orderNumbers"] = OrderNumbers(orders!),
            ["itemCount"] = AuditLog.Change(itemCountBefore, invoice.Items.Count),
            ["total"] = AuditLog.Change(totalBefore, invoice.Total),
        };
        return await SaveEditAsync(transaction, invoice, request.Version, AuditActions.InvoiceOrdersUpdated, changes, caller.CanSeePrices, cancellationToken);
    }

    // ---- Issuance ---------------------------------------------------------------------------------

    /// <summary>
    /// Issues a draft, idempotently for <paramref name="idempotencyKey"/>. In one transaction: the invoice
    /// row is locked; version and status are checked; an order invoice locks its orders (by id) and checks
    /// them again (status <c>Ready</c>/<c>Delivered</c>, no other active issued invoice, and products,
    /// quantities, price snapshots and totals equal to the draft's copy; non-financial changes such as
    /// <c>Ready → Delivered</c>, notes or assignments don't matter); the customer (and for a direct invoice
    /// the dentist and products) are checked again; the number <c>INV-YYYY-NNNNN</c> and the Europe/Tirane
    /// issue date are assigned; the order links become active; the complete PDF snapshot is stored as a
    /// Pending PDF and the audit entry is written. After the commit the PDF is generated; a failure leaves
    /// the invoice issued and the PDF pending for the recovery service. The orders' status never changes.
    /// </summary>
    /// <returns>
    /// The issued invoice (also for a retry of the same request by the same user, before any status or
    /// version check); 404; 409 <c>idempotency_key_reused</c>, <c>concurrency_conflict</c>,
    /// <c>invoice_transition_not_allowed</c>, <c>invoice_order_not_eligible</c>,
    /// <c>invoice_order_already_invoiced</c>, <c>invoice_orders_mismatch</c>, <c>invoice_billing_data_changed</c>,
    /// <c>customer_inactive</c>, <c>dentist_inactive</c>, <c>product_inactive</c>, <c>laboratory_settings_incomplete</c>.
    /// </returns>
    public async Task<AdministrationResult<InvoiceResponse>> IssueAsync(Guid id, Guid idempotencyKey, IssueInvoiceRequest request, InvoiceCaller caller, CancellationToken cancellationToken)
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
            var invoice = await LockAsync(id, cancellationToken);
            if (invoice is null)
            {
                return AdministrationResult.NotFound<InvoiceResponse>();
            }

            // A concurrent request with this key may have issued it while this one waited for the lock.
            if (invoice.IssueIdempotencyKey == idempotencyKey)
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await ReplayIssueAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                    ?? throw new InvalidOperationException("The invoice carries the key, but no replay was found.");
            }

            if (invoice.Version != request.Version)
            {
                return AdministrationResult.Conflict<InvoiceResponse>(AdministrationErrorCodes.ConcurrencyConflict);
            }

            if (!InvoiceLifecycle.CanIssue(invoice.Status))
            {
                return AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.TransitionNotAllowed);
            }

            var items = invoice.Items.OrderBy(item => item.LineNumber).ToList();
            Dictionary<Guid, Order> orders = [];
            if (invoice.Kind == InvoiceKinds.Orders)
            {
                var revalidation = await RevalidateOrdersAsync(invoice, items, cancellationToken);
                if (revalidation.Error is not null)
                {
                    return Fail(revalidation.Error);
                }

                orders = revalidation.Orders!;
            }

            // Eligibility of the parties again at issuance (locked until commit): customer → dentist → products.
            var usable = await customers.CheckUsableForNewDocumentAsync(invoice.CustomerId, invoice.DentistId, cancellationToken);
            if (!usable.Succeeded)
            {
                return Fail(usable.Error!);
            }

            if (invoice.Kind == InvoiceKinds.Direct)
            {
                var productsUsable = await catalog.CheckUsableForNewDocumentAsync([.. items.Select(item => item.ProductId)], index => $"items[{index}].productId", cancellationToken);
                if (!productsUsable.Succeeded)
                {
                    return Fail(productsUsable.Error!);
                }
            }

            var (laboratory, printPatientReferences) = await pdfs.CaptureLaboratoryAsync(DocumentTypes.Invoice, invoice.Currency, cancellationToken);
            if (string.IsNullOrWhiteSpace(laboratory.Name))
            {
                return AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.LaboratorySettingsIncomplete);
            }

            var customer = await db.Set<Customer>().AsNoTracking().SingleAsync(row => row.Id == invoice.CustomerId, cancellationToken);
            var dentistName = invoice.DentistId is { } dentistId
                ? await db.Set<Dentist>().AsNoTracking().Where(row => row.Id == dentistId).Select(row => row.FullName).SingleAsync(cancellationToken)
                : null;

            // The number and date come last: everything before can still fail without touching the sequence.
            var issueDate = BusinessCalendar.Today(timeProvider);
            var number = await numbers.AllocateAsync(DocumentTypes.Invoice, cancellationToken);
            var lines = items.Select(item =>
            {
                var order = item.SourceOrderId is { } orderId ? orders[orderId] : null;
                return new DocumentLineSnapshot(
                    item.ProductCode,
                    item.ProductName,
                    order?.Number,
                    order is null ? invoice.PatientReference : order.PatientReference,
                    item.Quantity,
                    item.UnitPrice,
                    item.LineTotal);
            });
            var snapshot = new DocumentSnapshot(
                DocumentTypes.Invoice,
                number,
                issueDate,
                invoice.Currency,
                laboratory,
                new CustomerSnapshot(customer.Name, customer.BusinessIdentifier, customer.Address, customer.Phone, customer.Email),
                dentistName,
                null,
                printPatientReferences,
                [.. lines],
                invoice.Total,
                invoice.Notes);
            pdfId = pdfs.Enqueue(invoice.Id, snapshot);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            invoice.Number = number;
            invoice.IssueDate = issueDate;
            invoice.IssuedAt = now;
            invoice.IssuedByUserId = caller.UserId;
            invoice.IssueIdempotencyKey = idempotencyKey;
            invoice.IssueRequestFingerprint = fingerprint;
            invoice.PdfId = pdfId;
            invoice.Status = InvoiceStatuses.Issued; // the database activates the order links with it
            invoice.UpdatedAt = now;
            db.Entry(invoice).Property(row => row.Version).OriginalValue = request.Version;

            var changes = new Dictionary<string, object?>
            {
                ["number"] = number,
                ["status"] = AuditLog.Change(InvoiceStatuses.Draft, InvoiceStatuses.Issued),
                ["kind"] = invoice.Kind,
                ["customerId"] = invoice.CustomerId,
                ["currency"] = invoice.Currency,
                ["issueDate"] = issueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["itemCount"] = items.Count,
                ["total"] = invoice.Total,
            };
            if (orders.Count > 0)
            {
                changes["orderCount"] = orders.Count;
                changes["orderNumbers"] = OrderNumbers(orders.Values);
            }

            audit.Add(AuditActions.InvoiceIssued, AuditEntityTypes.Invoice, invoice.Id.ToString(), changes);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: IssueIdempotencyIndexName })
            {
                // The key was committed concurrently for another invoice: roll back (releasing the number) and replay.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return await ReplayIssueAsync(idempotencyKey, fingerprint, caller, cancellationToken)
                    ?? throw new InvalidOperationException("The idempotency key was taken, but no invoice with it exists.");
            }
            catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: InvoiceOrderConfiguration.ActiveOrderIndexName })
            {
                // Not reachable while the orders are locked and checked first; the partial unique index is the final guard.
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.OrderAlreadyInvoiced);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();

        // After the commit, without any transaction or lock: a failure is recorded on the PDF row and
        // retried by the recovery service; the issued invoice is never affected.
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

    // ---- Cancellation (T24) -----------------------------------------------------------------------

    /// <summary>
    /// Cancels a draft or an issued invoice with a reason (D013). Number, issue date, lines, snapshots,
    /// PDF reference and order links are kept unchanged as history; only the status changes. For an issued
    /// invoice the database moves its order links to <c>Cancelled</c> in the same statement (the cascading
    /// <c>(InvoiceId, InvoiceStatus)</c> foreign key), which releases the orders for a new invoice. Orders
    /// themselves are never changed (status, lines, version).
    /// </summary>
    /// <remarks>
    /// <para>Lock order as at issuance: the invoice row (<c>FOR UPDATE</c>), then, for an issued order invoice,
    /// its order rows by id (<c>FOR UPDATE</c>). So a cancellation and an issuance of the same invoice, two
    /// cancellations, or a cancellation and an issuance of another invoice over the same orders are
    /// serialized, and an order mutation waiting for the order row sees the committed answer.</para>
    /// <para>Payment guard (T26, D013): an invoice with active payment allocations can't be cancelled; the
    /// payments must be reversed first. Checked inside this transaction under the invoice row lock, which
    /// payment recording and reversal take before touching allocations, so a payment and a cancellation can't
    /// both succeed. The allocation check constraint (status copies kept by a cascading foreign key) makes
    /// the database refuse the status change as well.</para>
    /// </remarks>
    /// <returns>The cancelled invoice; 404; 409 <c>concurrency_conflict</c>, <c>invoice_transition_not_allowed</c> (already cancelled), <c>invoice_has_active_payments</c>.</returns>
    public async Task<AdministrationResult<InvoiceResponse>> CancelAsync(Guid id, CancelInvoiceRequest request, bool includePrices, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var invoice = await LockAsync(id, cancellationToken);
        if (invoice is null)
        {
            return AdministrationResult.NotFound<InvoiceResponse>();
        }

        if (invoice.Version != request.Version)
        {
            return AdministrationResult.Conflict<InvoiceResponse>(AdministrationErrorCodes.ConcurrencyConflict);
        }

        if (!InvoiceLifecycle.CanCancel(invoice.Status))
        {
            return AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.TransitionNotAllowed);
        }

        // D013 payment guard (T26), under the invoice row lock that payment recording and reversal also take:
        // the answer can't change before this transaction ends. The database check on the allocations is the final guard.
        if (await payments.HasActiveAllocationsAsync(invoice.Id, cancellationToken))
        {
            return AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.HasActivePayments);
        }

        var orderIds = invoice.Orders.Select(link => link.OrderId).ToArray();
        var changes = new Dictionary<string, object?>
        {
            ["number"] = invoice.Number,
            ["status"] = AuditLog.Change(invoice.Status, InvoiceStatuses.Cancelled),
            ["kind"] = invoice.Kind,
            ["reason"] = request.Reason.Trim(),
        };

        if (orderIds.Length > 0)
        {
            if (invoice.Status == InvoiceStatuses.Issued)
            {
                // The orders this cancellation releases: locked by id, as by issuance and order mutations.
                await db.Database
                    .SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM orders.orders WHERE "Id" = ANY({orderIds}) ORDER BY "Id" FOR UPDATE""")
                    .ToListAsync(cancellationToken);
                changes["releasedOrderCount"] = orderIds.Length;
            }

            var numbers = await db.Set<Order>().AsNoTracking().Where(order => orderIds.Contains(order.Id)).Select(order => order.Number).ToListAsync(cancellationToken);
            changes["orderNumbers"] = string.Join(", ", numbers.Order(StringComparer.Ordinal));
        }

        invoice.Status = InvoiceStatuses.Cancelled; // an issued invoice's links (and allocations) follow in the database
        try
        {
            return await SaveEditAsync(transaction, invoice, request.Version, AuditActions.InvoiceCancelled, changes, includePrices, cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: PaymentAllocationConfiguration.ActiveInvoiceIssuedConstraintName })
        {
            // Not reachable while the guard above runs under the invoice lock; the database check is final.
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.HasActivePayments);
        }
    }

    // ---- PDF (T24) --------------------------------------------------------------------------------

    /// <summary>
    /// The original PDF of an issued (or issued and later cancelled) invoice, found through the invoice's
    /// own PDF reference. A PDF not generated yet is generated on demand under the T19 claim (never twice,
    /// never from current data). No transaction or lock is held while rendering or streaming.
    /// </summary>
    /// <returns>The download; 404; 409 <c>invoice_not_issued</c>; <c>document_pdf_unavailable</c> (as a Conflict-kind error, mapped to 503 by the API).</returns>
    public async Task<AdministrationResult<DocumentPdfDownload>> OpenPdfAsync(Guid id, CancellationToken cancellationToken)
    {
        var invoice = await db.Set<Invoice>().AsNoTracking()
            .Where(row => row.Id == id)
            .Select(row => new { row.PdfId })
            .SingleOrDefaultAsync(cancellationToken);
        if (invoice is null)
        {
            return AdministrationResult.NotFound<DocumentPdfDownload>();
        }

        if (invoice.PdfId is null)
        {
            return AdministrationResult.Conflict<DocumentPdfDownload>(InvoiceErrorCodes.NotIssued);
        }

        var download = await pdfs.OpenAsync(DocumentTypes.Invoice, id, cancellationToken);
        return download is null
            ? AdministrationResult.Conflict<DocumentPdfDownload>(InvoiceErrorCodes.PdfUnavailable)
            : AdministrationResult.Ok(download);
    }

    // ---- Helpers ----------------------------------------------------------------------------------

    /// <summary>
    /// Locks the orders of a draft at issuance (<c>FOR UPDATE</c>, by id, held until commit, so order
    /// mutations and other issuances wait) and checks them again (D012). Returns the locked orders by id.
    /// </summary>
    private async Task<(Dictionary<Guid, Order>? Orders, AdministrationError? Error)> RevalidateOrdersAsync(Invoice invoice, IReadOnlyList<InvoiceItem> items, CancellationToken cancellationToken)
    {
        var orderIds = invoice.Orders.Select(link => link.OrderId).ToArray();
        await db.Database
            .SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM orders.orders WHERE "Id" = ANY({orderIds}) ORDER BY "Id" FOR UPDATE""")
            .ToListAsync(cancellationToken);

        // The locked rows can't change until commit, so the orders and their lines are a consistent state.
        var orders = await db.Set<Order>().AsNoTracking().Include(order => order.Items)
            .Where(order => orderIds.Contains(order.Id))
            .ToDictionaryAsync(order => order.Id, cancellationToken);

        if (orders.Values.Any(order => !InvoiceLifecycle.AcceptsOrder(order.Status)))
        {
            return (null, Conflict(InvoiceErrorCodes.OrderNotEligible));
        }

        if (orders.Values.Any(order => order.CustomerId != invoice.CustomerId || order.Currency != invoice.Currency))
        {
            return (null, Conflict(InvoiceErrorCodes.OrdersMismatch));
        }

        if (await db.Set<InvoiceOrder>().AnyAsync(link => orderIds.Contains(link.OrderId) && link.InvoiceStatus == InvoiceStatuses.Issued, cancellationToken))
        {
            return (null, Conflict(InvoiceErrorCodes.OrderAlreadyInvoiced));
        }

        foreach (var order in orders.Values)
        {
            if (!MatchesOrder(order, [.. items.Where(item => item.SourceOrderId == order.Id)]))
            {
                return (null, Conflict(InvoiceErrorCodes.BillingDataChanged));
            }
        }

        return (orders, null);
    }

    /// <summary>
    /// The billing-relevant data of the order equals the draft's copy (D012): the same order lines with the
    /// same product (and its snapshot), quantity, price snapshot and line total, and the same order total.
    /// Teeth, arch, shade, line order, notes, dates, assignments and the status are not billing data.
    /// </summary>
    internal static bool MatchesOrder(Order order, IReadOnlyList<InvoiceItem> copies)
    {
        if (copies.Count != order.Items.Count || copies.Select(copy => copy.SourceOrderItemId).Distinct().Count() != copies.Count)
        {
            return false;
        }

        var bySource = copies.ToDictionary(copy => copy.SourceOrderItemId!.Value);
        foreach (var line in order.Items)
        {
            if (!bySource.TryGetValue(line.Id, out var copy)
                || copy.ProductId != line.ProductId
                || copy.ProductCode != line.ProductCode
                || copy.ProductName != line.ProductName
                || copy.ProductUnit != line.ProductUnit
                || copy.Quantity != line.Quantity
                || copy.StandardPrice != line.StandardPrice
                || copy.SuggestedPrice != line.SuggestedPrice
                || copy.UnitPrice != line.UnitPrice
                || copy.PriceSource != line.PriceSource
                || copy.LineTotal != line.LineTotal)
            {
                return false;
            }
        }

        return Money.Total(copies.Select(copy => copy.LineTotal)) == order.Total;
    }

    /// <summary>
    /// The orders to copy into a draft, read <c>FOR SHARE</c> (by id) so a concurrent change waits for the
    /// copy or is seen by it, ordered by number. Checks: they exist, are <c>Ready</c>/<c>Delivered</c>, share
    /// one customer and currency (the invoice's, when given) and aren't on an active issued invoice.
    /// </summary>
    private async Task<(List<Order>? Orders, AdministrationError? Error)> SelectOrdersAsync(
        IReadOnlyList<Guid> orderIds, Guid? expectedCustomerId, string? expectedCurrency, CancellationToken cancellationToken)
    {
        var ids = orderIds.ToArray();
        var locked = (await db.Database
            .SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM orders.orders WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR SHARE""")
            .ToListAsync(cancellationToken)).ToHashSet();
        for (var index = 0; index < ids.Length; index++)
        {
            if (!locked.Contains(ids[index]))
            {
                return (null, new AdministrationError(AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, $"orderIds[{index}]", InvoiceMessages.UnknownOrder));
            }
        }

        var orders = await db.Set<Order>().AsNoTracking().Include(order => order.Items)
            .Where(order => ids.Contains(order.Id))
            .ToListAsync(cancellationToken);

        if (orders.Any(order => !InvoiceLifecycle.AcceptsOrder(order.Status)))
        {
            return (null, Conflict(InvoiceErrorCodes.OrderNotEligible));
        }

        var customerId = expectedCustomerId ?? orders[0].CustomerId;
        var currency = expectedCurrency ?? orders[0].Currency;
        if (orders.Any(order => order.CustomerId != customerId || order.Currency != currency))
        {
            return (null, Conflict(InvoiceErrorCodes.OrdersMismatch));
        }

        if (await db.Set<InvoiceOrder>().AnyAsync(link => ids.Contains(link.OrderId) && link.InvoiceStatus == InvoiceStatuses.Issued, cancellationToken))
        {
            return (null, Conflict(InvoiceErrorCodes.OrderAlreadyInvoiced));
        }

        return ([.. orders.OrderBy(order => order.Number, StringComparer.Ordinal)], null);
    }

    /// <summary>
    /// Adds the order links that are missing and copies every line of the orders (in order-number and
    /// line order) with its stored snapshot. <see cref="Money"/> only verifies the copy; a mismatch would
    /// mean a corrupted order and aborts (the database checks prevent it).
    /// </summary>
    private static void AddOrders(Invoice invoice, IReadOnlyList<Order> orders)
    {
        foreach (var order in orders)
        {
            if (invoice.Orders.All(link => link.OrderId != order.Id))
            {
                invoice.Orders.Add(new InvoiceOrder
                {
                    InvoiceId = invoice.Id,
                    OrderId = order.Id,
                    CustomerId = invoice.CustomerId,
                    Currency = invoice.Currency,
                    InvoiceKind = InvoiceKinds.Orders,
                    InvoiceStatus = InvoiceStatuses.Draft,
                });
            }

            foreach (var line in order.Items.OrderBy(item => item.LineNumber))
            {
                var item = new InvoiceItem
                {
                    Id = Guid.NewGuid(),
                    InvoiceId = invoice.Id,
                    Currency = invoice.Currency,
                    InvoiceKind = InvoiceKinds.Orders,
                    LineNumber = invoice.Items.Count + 1,
                    SourceOrderId = order.Id,
                    SourceOrderItemId = line.Id,
                    ProductId = line.ProductId,
                    ProductCode = line.ProductCode,
                    ProductName = line.ProductName,
                    ProductUnit = line.ProductUnit,
                    Quantity = line.Quantity,
                    StandardPrice = line.StandardPrice,
                    SuggestedPrice = line.SuggestedPrice,
                    UnitPrice = line.UnitPrice,
                    PriceSource = line.PriceSource,
                };
                if (!TrySetLineTotal(item) || item.LineTotal != line.LineTotal)
                {
                    throw new InvalidOperationException("An order line total doesn't match its snapshot.");
                }

                invoice.Items.Add(item);
            }

            if (Money.Total(invoice.Items.Where(item => item.SourceOrderId == order.Id).Select(item => item.LineTotal)) != order.Total)
            {
                throw new InvalidOperationException("An order total doesn't match its lines.");
            }
        }
    }

    /// <summary>The invoice for a repeated issue key, or 409 for a reused key; null when the key is new.</summary>
    private async Task<AdministrationResult<InvoiceResponse>?> ReplayIssueAsync(Guid idempotencyKey, string fingerprint, InvoiceCaller caller, CancellationToken cancellationToken)
    {
        var original = await db.Set<Invoice>().AsNoTracking()
            .Where(invoice => invoice.IssueIdempotencyKey == idempotencyKey)
            .Select(invoice => new { invoice.Id, invoice.IssueRequestFingerprint, invoice.IssuedByUserId })
            .SingleOrDefaultAsync(cancellationToken);
        if (original is null)
        {
            return null;
        }

        return original.IssuedByUserId == caller.UserId && original.IssueRequestFingerprint == fingerprint
            ? await GetAsync(original.Id, caller.CanSeePrices, cancellationToken)
            : AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.IdempotencyKeyReused);
    }

    /// <summary>Locks the invoice row for the transaction (always first) and loads it tracked with lines and order links; null when it doesn't exist.</summary>
    private async Task<Invoice?> LockAsync(Guid id, CancellationToken cancellationToken)
    {
        var locked = await db.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM billing.invoices WHERE "Id" = {id} FOR UPDATE""").ToListAsync(cancellationToken);
        if (locked.Count == 0)
        {
            return null;
        }

        return await db.Set<Invoice>().Include(row => row.Items).Include(row => row.Orders).AsSplitQuery().SingleAsync(row => row.Id == id, cancellationToken);
    }

    /// <summary>409 <c>concurrency_conflict</c> for a stale version, 409 <c>invoice_not_editable</c> for a non-draft; null when allowed.</summary>
    private static AdministrationResult<InvoiceResponse>? CheckEditable(Invoice invoice, uint version)
    {
        if (invoice.Version != version)
        {
            return AdministrationResult.Conflict<InvoiceResponse>(AdministrationErrorCodes.ConcurrencyConflict);
        }

        return InvoiceLifecycle.AllowsEdits(invoice.Status) ? null : AdministrationResult.Conflict<InvoiceResponse>(InvoiceErrorCodes.NotEditable);
    }

    /// <summary>Writes the invoice row with the client's version (always, so a stale version is a 409), audits real changes and commits.</summary>
    private async Task<AdministrationResult<InvoiceResponse>> SaveEditAsync(
        IDbContextTransaction transaction,
        Invoice invoice,
        uint version,
        string action,
        Dictionary<string, object?> changes,
        bool includePrices,
        CancellationToken cancellationToken)
    {
        db.Entry(invoice).Property(row => row.Version).OriginalValue = version;
        db.Entry(invoice).State = EntityState.Modified;
        if (changes.Count > 0)
        {
            invoice.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
            audit.Add(action, AuditEntityTypes.Invoice, invoice.Id.ToString(), changes);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return await GetAsync(invoice.Id, includePrices, cancellationToken);
    }

    private static InvoiceItem? NewDirectItem(
        string currency,
        int index,
        InvoiceItemRequest line,
        IReadOnlyDictionary<Guid, ResolvedPrice> resolved,
        IReadOnlyDictionary<Guid, ProductSnapshot> snapshots,
        InvoiceCaller caller,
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
        var item = new InvoiceItem
        {
            Id = Guid.NewGuid(),
            Currency = currency,
            InvoiceKind = InvoiceKinds.Direct,
            LineNumber = index + 1,
            ProductId = line.ProductId,
            ProductCode = product.Code,
            ProductName = product.Name,
            ProductUnit = product.Unit,
            Quantity = line.Quantity,
            StandardPrice = snapshot.StandardPrice,
            SuggestedPrice = snapshot.SuggestedPrice,
            UnitPrice = snapshot.FinalPrice,
            PriceSource = snapshot.Source,
        };
        if (!TrySetLineTotal(item))
        {
            error = new AdministrationError(AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, $"items[{index}].quantity", InvoiceMessages.Total);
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

    private static Dictionary<string, object?> CreatedChanges(Invoice invoice, List<Order> orders)
    {
        var changes = new Dictionary<string, object?>
        {
            ["kind"] = invoice.Kind,
            ["customerId"] = invoice.CustomerId,
            ["currency"] = invoice.Currency,
            ["itemCount"] = invoice.Items.Count,
            ["total"] = invoice.Total,
        };
        if (invoice.DentistId is { } dentistId)
        {
            changes["dentistId"] = dentistId;
        }

        if (orders.Count > 0)
        {
            changes["orderCount"] = orders.Count;
            changes["orderNumbers"] = OrderNumbers(orders);
        }

        return changes;
    }

    /// <summary>The order numbers as one plain value (an identifying audit field, visible without <c>Prices.View</c>).</summary>
    private static string OrderNumbers(IEnumerable<Order> orders) =>
        string.Join(", ", orders.Select(order => order.Number).Order(StringComparer.Ordinal));

    private static bool TrySetLineTotal(InvoiceItem item)
    {
        item.LineTotal = Money.LineTotal(item.Currency, item.Quantity, item.UnitPrice);
        return Money.IsStorable(item.LineTotal);
    }

    private static bool TrySetTotal(Invoice invoice)
    {
        invoice.Total = Money.Total(invoice.Items.Select(item => item.LineTotal));
        return Money.IsStorable(invoice.Total);
    }

    /// <summary>SHA-256 of the issue request (the invoice and the version the caller reviewed).</summary>
    private static string IssueFingerprint(Guid id, uint version) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"invoice-issue|{id:N}|{version}"))));

    private static AdministrationError Conflict(string code) => new(AdministrationFailure.Conflict, code);

    private static AdministrationResult<InvoiceResponse> Fail(AdministrationError error) => AdministrationResult.Fail<InvoiceResponse>(error);

    private static InvoiceResponse ToResponse(Invoice invoice, bool includePrices)
    {
        var orders = invoice.Orders
            .Select(link => new InvoiceOrderReference(link.OrderId, link.Order!.Number))
            .OrderBy(order => order.Number, StringComparer.Ordinal)
            .ToList();
        var byId = orders.ToDictionary(order => order.Id);
        return new InvoiceResponse(
            invoice.Id,
            invoice.Number,
            invoice.Status,
            invoice.Kind,
            new InvoicePartyReference(invoice.CustomerId, invoice.Customer!.Name),
            invoice.Dentist is { } dentist ? new InvoicePartyReference(dentist.Id, dentist.FullName) : null,
            invoice.PatientReference,
            invoice.Currency,
            invoice.IssueDate,
            invoice.Notes,
            orders,
            [.. invoice.Items.OrderBy(item => item.LineNumber).Select(item => ToResponse(item, item.SourceOrderId is { } orderId ? byId[orderId] : null, includePrices))],
            includePrices ? Currencies.AtScale(invoice.Currency, invoice.Total) : null,
            invoice.CreatedAt,
            invoice.UpdatedAt,
            invoice.IssuedAt,
            invoice.Version);
    }

    private static InvoiceItemResponse ToResponse(InvoiceItem item, InvoiceOrderReference? order, bool includePrices) => new(
        item.Id,
        item.LineNumber,
        order,
        item.SourceOrderItemId,
        item.ProductId,
        item.ProductCode,
        item.ProductName,
        item.ProductUnit,
        item.Quantity,
        includePrices
            ? new InvoiceItemPrices(
                AtScale(item.Currency, item.StandardPrice),
                AtScale(item.Currency, item.SuggestedPrice),
                Currencies.AtScale(item.Currency, item.UnitPrice),
                item.PriceSource,
                Currencies.AtScale(item.Currency, item.LineTotal))
            : null);

    private static decimal? AtScale(string currency, decimal? amount) => amount is { } value ? Currencies.AtScale(currency, value) : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record ProductSnapshot(string Code, string Name, string Unit);
}
