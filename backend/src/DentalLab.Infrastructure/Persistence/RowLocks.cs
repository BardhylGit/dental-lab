namespace DentalLab.Infrastructure.Persistence;

/// <summary>
/// A row's id and active flag, read with <c>FOR SHARE</c> by the eligibility checks for new document
/// data (T15). Inside the caller's transaction the shared lock is held until commit, so a concurrent
/// deactivation or deletion of the row waits for the document instead of slipping in between the check
/// and the insert. Every check locks in the same order (customer, dentist, products by id, users by id).
/// </summary>
internal sealed class LockedActiveRow
{
    public Guid Id { get; set; }

    public bool IsActive { get; set; }
}
