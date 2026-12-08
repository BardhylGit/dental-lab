using System.Text.Json;
using DentalLab.Application.Audit;
using DentalLab.Infrastructure.Persistence;

namespace DentalLab.Infrastructure.Audit;

/// <summary>
/// Writes audit entries (T09). <see cref="Add"/> only adds the row to the shared
/// <see cref="DentalLabDbContext"/>, so it is saved by the business change's own
/// <c>SaveChanges</c>, inside the same transaction: the entry and the change commit or roll back
/// together. No event bus, no outbox, no separate connection.
/// </summary>
/// <remarks>
/// Values are deliberately minimal (D002): identifiers, role names, flags and the business fields of
/// the laboratory settings. Personal fields of users (full name, email) are recorded only as "changed",
/// without values. As a second line of defence, a change whose field name looks like a secret
/// (password, hash, stamp, token, secret, cookie, connection string) is refused with an exception.
/// </remarks>
public sealed class AuditLog(DentalLabDbContext db, IAuditContext context, TimeProvider timeProvider)
{
    private static readonly string[] ForbiddenFieldFragments = ["password", "hash", "stamp", "token", "secret", "cookie", "connection"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Adds an entry for the current actor (or <paramref name="actorUserId"/>/<paramref name="actorUserName"/>
    /// when the event has its own actor, such as a sign-in).
    /// </summary>
    public AuditEntry Add(
        string action,
        string entityType,
        string? entityId,
        IReadOnlyDictionary<string, object?>? changes = null,
        Guid? actorUserId = null,
        string? actorUserName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);

        var entry = new AuditEntry
        {
            OccurredAt = timeProvider.GetUtcNow().UtcDateTime,
            ActorUserId = actorUserId ?? context.ActorUserId,
            ActorUserName = actorUserId is null ? context.ActorUserName : actorUserName,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            CorrelationId = context.CorrelationId,
            Changes = Serialize(changes),
        };
        db.Add(entry);
        return entry;
    }

    /// <summary>Drops an entry that was added for a change that then failed before being saved.</summary>
    public void Discard(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        db.Entry(entry).State = Microsoft.EntityFrameworkCore.EntityState.Detached;
    }

    /// <summary>Saves pending changes; for events that are not part of another change (sign-in, sign-out).</summary>
    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    /// <summary>An old → new pair, for <c>changes</c>.</summary>
    public static Dictionary<string, object?> Change(object? from, object? to) => new() { ["from"] = from, ["to"] = to };

    internal static string? Serialize(IReadOnlyDictionary<string, object?>? changes)
    {
        if (changes is null || changes.Count == 0)
        {
            return null;
        }

        EnsureNoSecretFields(changes);
        return JsonSerializer.Serialize(changes, JsonOptions);
    }

    private static void EnsureNoSecretFields(IReadOnlyDictionary<string, object?> changes)
    {
        foreach (var (key, value) in changes)
        {
            if (ForbiddenFieldFragments.Any(fragment => key.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"Audit field '{key}' looks like a secret and is never recorded.");
            }

            if (value is IReadOnlyDictionary<string, object?> nested)
            {
                EnsureNoSecretFields(nested);
            }
        }
    }
}
