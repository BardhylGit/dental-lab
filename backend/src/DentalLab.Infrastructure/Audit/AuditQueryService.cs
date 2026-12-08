using DentalLab.Application.Audit;
using DentalLab.Application.Common;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Audit;

/// <summary>Reads the audit trail, newest first, filtered server-side and paged (T09). Read-only.</summary>
public sealed class AuditQueryService(DentalLabDbContext db)
{
    public async Task<PagedResult<AuditEntryResponse>> ListAsync(PageRequest paging, AuditListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);

        var query = db.Set<AuditEntry>().AsNoTracking();
        if (filter.From is { } from)
        {
            var fromUtc = from.UtcDateTime;
            query = query.Where(entry => entry.OccurredAt >= fromUtc);
        }

        if (filter.To is { } to)
        {
            var toUtc = to.UtcDateTime;
            query = query.Where(entry => entry.OccurredAt < toUtc);
        }

        if (!string.IsNullOrWhiteSpace(filter.Action))
        {
            var action = filter.Action.Trim();
            query = query.Where(entry => entry.Action == action);
        }

        if (!string.IsNullOrWhiteSpace(filter.EntityType))
        {
            var entityType = filter.EntityType.Trim();
            query = query.Where(entry => entry.EntityType == entityType);
        }

        if (!string.IsNullOrWhiteSpace(filter.EntityId))
        {
            var entityId = filter.EntityId.Trim();
            query = query.Where(entry => entry.EntityId == entityId);
        }

        if (filter.ActorUserId is { } actorUserId)
        {
            query = query.Where(entry => entry.ActorUserId == actorUserId);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(entry => entry.OccurredAt)
            .ThenByDescending(entry => entry.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .Select(entry => new AuditEntryResponse(
                entry.Id,
                entry.OccurredAt,
                entry.ActorUserId,
                entry.ActorUserName,
                entry.Action,
                entry.EntityType,
                entry.EntityId,
                entry.CorrelationId,
                entry.Changes))
            .ToListAsync(cancellationToken);

        return new PagedResult<AuditEntryResponse>(items, paging.Page, paging.PageSize, total);
    }
}
