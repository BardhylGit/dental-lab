namespace DentalLab.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL schema per module (ADR 0002). Entity configurations place their tables with
/// <c>ToTable("name", DbSchemas.X)</c>. Reporting has no schema: it only runs read-only queries.
/// </summary>
public static class DbSchemas
{
    public const string Identity = "identity";
    public const string Settings = "settings";
    public const string Audit = "audit";
    public const string Customers = "customers";
    public const string Catalog = "catalog";
    public const string Orders = "orders";
    public const string Documents = "documents";
    public const string Quotations = "quotations";
    public const string Billing = "billing";
    public const string Inventory = "inventory";

    /// <summary>
    /// Holds the EF Core migrations history table, separate from the module schemas.
    /// EF Core creates it automatically on the first migration.
    /// </summary>
    public const string Migrations = "migrations";

    /// <summary>All module schemas, in creation order.</summary>
    public static IReadOnlyList<string> Modules { get; } =
    [
        Identity,
        Settings,
        Audit,
        Customers,
        Catalog,
        Orders,
        Documents,
        Quotations,
        Billing,
        Inventory,
    ];
}
