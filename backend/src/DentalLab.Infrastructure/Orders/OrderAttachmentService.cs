using DentalLab.Application.Audit;
using DentalLab.Application.Identity;
using DentalLab.Application.Orders;
using DentalLab.Domain.Orders;
using DentalLab.Infrastructure.Audit;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Orders;

/// <summary>An opened attachment for download.</summary>
public sealed record AttachmentDownload(Stream Content, string FileName, string ContentType);

/// <summary>
/// Order attachments (T18, D018): metadata in <c>orders.order_attachments</c>, content in the
/// <see cref="AttachmentStore"/>. Attachments are separate from the order's financial data: adding or
/// removing one never changes the order, its version or its snapshots.
/// </summary>
/// <remarks>
/// <para>Lifecycle: attachments of every order stay readable; adding and removing are refused (409
/// <c>order_not_editable</c>) once the order is <c>Cancelled</c>. Both read the order row <c>FOR SHARE</c>
/// inside their transaction, so a concurrent cancellation (which writes that row) either waits for the
/// attachment change or is seen by it; it can't slip in between the check and the commit.</para>
/// <para>Removal is logical: the record keeps its metadata with <c>DeletedAt</c>/<c>DeletedByUserId</c>
/// and the file stays on disk (physical deletion is a future maintenance job outside the backup window).</para>
/// <para>Audit entries carry ids, format, size and SHA-256 only, never the file name (which may contain
/// patient data), a path or the content.</para>
/// </remarks>
public sealed class OrderAttachmentService(DentalLabDbContext db, AuditLog audit, TimeProvider timeProvider)
{
    /// <summary>The active attachments of the order, oldest first; 404 for an unknown order.</summary>
    public async Task<AdministrationResult<IReadOnlyList<AttachmentResponse>>> ListAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (!await db.Set<Order>().AnyAsync(order => order.Id == orderId, cancellationToken))
        {
            return AdministrationResult.NotFound<IReadOnlyList<AttachmentResponse>>();
        }

        var rows = await Active(orderId)
            .OrderBy(attachment => attachment.UploadedAt)
            .ThenBy(attachment => attachment.Id)
            .Select(Projection())
            .ToListAsync(cancellationToken);
        return AdministrationResult.Ok<IReadOnlyList<AttachmentResponse>>(rows);
    }

    /// <summary>
    /// The early check before an upload is read: 404 for an unknown order, 409 <c>order_not_editable</c>
    /// for a cancelled one. <see cref="AddAsync"/> checks again under a lock.
    /// </summary>
    public async Task<AdministrationResult<Done>> CheckCanAddAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var status = await db.Set<Order>().Where(order => order.Id == orderId).Select(order => order.Status).SingleOrDefaultAsync(cancellationToken);
        return status switch
        {
            null => AdministrationResult.NotFound<Done>(),
            _ when !OrderLifecycle.AllowsAttachmentChanges(status) => AdministrationResult.Conflict<Done>(OrderErrorCodes.NotEditable),
            _ => AdministrationResult.Ok(default(Done)),
        };
    }

    /// <summary>
    /// Records a staged upload: locks the order row <c>FOR SHARE</c>, checks it again, publishes the file
    /// (rename to its final name), then commits the record with its audit entry. On a refusal the staged
    /// file is not published (the caller deletes the temporary file).
    /// </summary>
    public async Task<AdministrationResult<AttachmentResponse>> AddAsync(Guid orderId, StagedAttachment staged, string fileName, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staged);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await LockOrderAsync(orderId, cancellationToken);
        if (order is null)
        {
            return AdministrationResult.NotFound<AttachmentResponse>();
        }

        if (!OrderLifecycle.AllowsAttachmentChanges(order.Status))
        {
            return AdministrationResult.Conflict<AttachmentResponse>(OrderErrorCodes.NotEditable);
        }

        var attachment = new OrderAttachment
        {
            Id = Guid.NewGuid(),
            OrderId = orderId,
            FileName = fileName,
            StoredName = staged.StoredName,
            Format = staged.Format,
            SizeBytes = staged.SizeBytes,
            Sha256 = staged.Sha256,
            UploadedAt = timeProvider.GetUtcNow().UtcDateTime,
            UploadedByUserId = userId,
        };
        db.Add(attachment);
        audit.Add(AuditActions.OrderAttachmentAdded, AuditEntityTypes.OrderAttachment, attachment.Id.ToString(), new Dictionary<string, object?>
        {
            ["orderId"] = orderId,
            ["number"] = order.Number,
            ["format"] = attachment.Format,
            ["sizeBytes"] = attachment.SizeBytes,
            ["sha256"] = attachment.Sha256,
        });

        // The file exists under its final name before the reference is committed (D024).
        AttachmentStore.Publish(staged);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        db.ChangeTracker.Clear();
        return AdministrationResult.Ok(await Active(orderId).Where(row => row.Id == attachment.Id).Select(Projection()).SingleAsync(cancellationToken));
    }

    /// <summary>
    /// Removes an attachment logically (the file is kept). 404 for an unknown order or an attachment
    /// that isn't an active attachment of this order; 409 <c>order_not_editable</c> for a cancelled order.
    /// </summary>
    public async Task<AdministrationResult<Done>> RemoveAsync(Guid orderId, Guid attachmentId, Guid userId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await LockOrderAsync(orderId, cancellationToken);
        if (order is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        if (!OrderLifecycle.AllowsAttachmentChanges(order.Status))
        {
            return AdministrationResult.Conflict<Done>(OrderErrorCodes.NotEditable);
        }

        // Locked so that of two concurrent removals the second sees the first and answers 404.
        await db.Database.ExecuteSqlAsync(
            $"""SELECT 1 FROM orders.order_attachments WHERE "Id" = {attachmentId} AND "OrderId" = {orderId} FOR UPDATE""", cancellationToken);
        var attachment = await Active(orderId).AsTracking().SingleOrDefaultAsync(row => row.Id == attachmentId, cancellationToken);
        if (attachment is null)
        {
            return AdministrationResult.NotFound<Done>();
        }

        attachment.DeletedAt = timeProvider.GetUtcNow().UtcDateTime;
        attachment.DeletedByUserId = userId;
        audit.Add(AuditActions.OrderAttachmentRemoved, AuditEntityTypes.OrderAttachment, attachment.Id.ToString(), new Dictionary<string, object?>
        {
            ["orderId"] = orderId,
            ["number"] = order.Number,
            ["format"] = attachment.Format,
            ["sizeBytes"] = attachment.SizeBytes,
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AdministrationResult.Ok(default(Done));
    }

    /// <summary>
    /// Opens an active attachment of the order for download: 404 <c>not_found</c> when it isn't one
    /// (another order's attachment included), 404 <c>attachment_file_missing</c> when its file is gone.
    /// </summary>
    public async Task<AdministrationResult<AttachmentDownload>> OpenAsync(Guid orderId, Guid attachmentId, AttachmentStore store, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);

        var attachment = await Active(orderId)
            .Where(row => row.Id == attachmentId)
            .Select(row => new { row.StoredName, row.FileName, row.Format })
            .SingleOrDefaultAsync(cancellationToken);
        if (attachment is null)
        {
            return AdministrationResult.NotFound<AttachmentDownload>();
        }

        var content = store.Open(attachment.StoredName);
        return content is null
            ? AdministrationResult.Fail<AttachmentDownload>(new AdministrationError(AdministrationFailure.NotFound, AttachmentErrorCodes.FileMissing))
            : AdministrationResult.Ok(new AttachmentDownload(content, attachment.FileName, AttachmentFormats.ContentType(attachment.Format)));
    }

    private IQueryable<OrderAttachment> Active(Guid orderId) =>
        db.Set<OrderAttachment>().AsNoTracking().Where(attachment => attachment.OrderId == orderId && attachment.DeletedAt == null);

    private static System.Linq.Expressions.Expression<Func<OrderAttachment, AttachmentResponse>> Projection() =>
        attachment => new AttachmentResponse(
            attachment.Id,
            attachment.OrderId,
            attachment.FileName,
            attachment.Format,
            attachment.Format == AttachmentFormats.Jpeg ? "image/jpeg"
                : attachment.Format == AttachmentFormats.Png ? "image/png"
                : attachment.Format == AttachmentFormats.Pdf ? "application/pdf"
                : "application/octet-stream",
            attachment.SizeBytes,
            attachment.Sha256,
            attachment.UploadedAt,
            attachment.UploadedBy == null ? null : new EmployeeReference(attachment.UploadedBy.Id, attachment.UploadedBy.FullName));

    /// <summary>The order's status and number, with the row locked <c>FOR SHARE</c> until the transaction ends.</summary>
    private async Task<LockedOrder?> LockOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<LockedOrder>(
            $"""SELECT "Number", "Status" FROM orders.orders WHERE "Id" = {orderId} FOR SHARE""").ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }

    private sealed class LockedOrder
    {
        public string Number { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;
    }
}
