using System.Diagnostics.CodeAnalysis;

namespace DentalLab.Infrastructure.Identity;

/// <summary>
/// An application role (D026): a configurable set of catalog permissions. Each user has exactly one.
/// The name is for people only; authorization never looks at it.
/// </summary>
public sealed class Role
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Upper-case invariant <see cref="Name"/>; unique, so names are unique ignoring case.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>Optimistic-concurrency token (PostgreSQL <c>xmin</c>).</summary>
    public uint Version { get; set; }

    public List<RolePermission> Permissions { get; } = [];

    public static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().ToUpperInvariant();
    }
}

/// <summary>One permission granted by a role (many-to-many between roles and the catalog).</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Named after the approved data model (ROLE_PERMISSION, ADR 0003).")]
public sealed class RolePermission
{
    public Guid RoleId { get; set; }

    public string Permission { get; set; } = string.Empty;
}

/// <summary>
/// A row of the seeded permission catalog (<c>identity.permissions</c>). It exists so the database
/// rejects role permissions outside the catalog; the catalog itself is defined in code
/// (<see cref="DentalLab.Application.Identity.Permissions"/>).
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Named after the approved data model (PERMISSION, ADR 0003).")]
public sealed class CatalogPermission
{
    public string Code { get; set; } = string.Empty;
}
