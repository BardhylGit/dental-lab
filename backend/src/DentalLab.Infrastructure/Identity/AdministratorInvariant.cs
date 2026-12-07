using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// The last-administrator invariant (D026, ADR 0003): there is always at least one
/// <em>eligible administrator</em>, i.e. an active user with application access
/// (<c>IsActive</c> and <c>CanLogin</c>) whose role grants every permission in
/// <see cref="Permissions.Administration"/>. Role names play no part.
/// </summary>
/// <remarks>
/// Concurrency: every operation that can add or remove administrative capability (user and role
/// changes, role deletion, bootstrap) runs in a transaction that first takes one transaction-scoped
/// PostgreSQL advisory lock, applies its change, then counts the eligible administrators and rolls
/// back if none is left. The lock serializes these operations, so two concurrent requests can't each
/// see the other administrator and both succeed. Under READ COMMITTED each statement sees the work of
/// the previous lock holder, which committed before releasing the lock.
/// </remarks>
internal static class AdministratorInvariant
{
    /// <summary>The advisory lock key for identity administration ("DLIDADM").</summary>
    internal const long LockKey = 0x444C_4944_4144_4D;

    /// <summary>Begins a transaction holding the identity-administration lock (released at commit or rollback).</summary>
    public static async Task<IDbContextTransaction> BeginAsync(DentalLabDbContext db, CancellationToken cancellationToken)
    {
        var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", cancellationToken);
        return transaction;
    }

    /// <summary>Number of eligible administrators, as seen inside the current transaction.</summary>
    public static Task<int> CountEligibleAdministratorsAsync(DentalLabDbContext db, CancellationToken cancellationToken)
    {
        var required = Permissions.Administration.ToList();
        var count = required.Count;
        return db.Users.CountAsync(
            user => user.IsActive && user.CanLogin
                && db.RolePermissions.Count(permission => permission.RoleId == user.RoleId && required.Contains(permission.Permission)) == count,
            cancellationToken);
    }
}
