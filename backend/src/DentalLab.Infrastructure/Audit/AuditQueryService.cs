using DentalLab.Application.Audit;
using DentalLab.Application.Common;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DentalLab.Infrastructure.Audit;

/// <summary>
/// Reads the audit trail, newest first, filtered server-side and paged (T09). Read-only. Values the
/// caller may not see (prices without <c>Prices.View</c>) are hidden by <see cref="AuditValueProtection"/>.
/// </summary>
public sealed class AuditQueryService(DentalLabDbContext db)
{
    /// <param name="hasPermission">The caller's current effective permissions.</param>
    public async Task<PagedResult<AuditEntryResponse>> ListAsync(PageRequest paging, AuditListFilter filter, Func<string, bool> hasPermission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paging);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(hasPermission);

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
        var entries = await query
            .OrderByDescending(entry => entry.OccurredAt)
            .ThenByDescending(entry => entry.Id)
            .Skip(paging.Skip)
            .Take(paging.PageSize)
            .ToListAsync(cancellationToken);

        var items = entries.Select(entry => new AuditEntryResponse(
                entry.Id,
                entry.OccurredAt,
                entry.ActorUserId,
                entry.ActorUserName,
                entry.Action,
                entry.EntityType,
                entry.EntityId,
                entry.CorrelationId,
                AuditValueProtection.ForCaller(entry.Action, entry.Changes, hasPermission)))
            .ToList();

        return new PagedResult<AuditEntryResponse>(items, paging.Page, paging.PageSize, total);
    }
}
