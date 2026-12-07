namespace DentalLab.Application.Identity;

/// <summary>
/// The fixed permission catalog defined by the application (backlog §5, D026). Roles are
/// configurable sets of these identifiers; there are no other permissions, no per-user overrides,
/// no hierarchy and no inheritance. A read permission never implies an edit permission.
/// </summary>
/// <remarks>
/// The catalog is also seeded into <c>identity.permissions</c> by migration, so the database rejects
/// any role permission that isn't in it. Adding a permission therefore needs a code change and a
/// migration.
/// </remarks>
public static class Permissions
{
    public const string DashboardView = "Dashboard.View";
    public const string CustomersView = "Customers.View";
    public const string CustomersManage = "Customers.Manage";
    public const string ProductsView = "Products.View";
    public const string ProductsManage = "Products.Manage";
    public const string PricesView = "Prices.View";
    public const string PricesManage = "Prices.Manage";
    public const string PricesManageCustomerPrices = "Prices.ManageCustomerPrices";
    public const string PricesOverride = "Prices.Override";
    public const string OrdersView = "Orders.View";
    public const string OrdersCreate = "Orders.Create";
    public const string OrdersEdit = "Orders.Edit";
    public const string OrdersUpdateStatus = "Orders.UpdateStatus";
    public const string OrdersAssign = "Orders.Assign";
    public const string OrdersCancel = "Orders.Cancel";
    public const string OrdersReopen = "Orders.Reopen";
    public const string AttachmentsView = "Attachments.View";
    public const string AttachmentsManage = "Attachments.Manage";
    public const string QuotationsView = "Quotations.View";
    public const string QuotationsManage = "Quotations.Manage";
    public const string QuotationsIssue = "Quotations.Issue";
    public const string QuotationsCancel = "Quotations.Cancel";
    public const string InvoicesView = "Invoices.View";
    public const string InvoicesCreate = "Invoices.Create";
    public const string InvoicesCancel = "Invoices.Cancel";
    public const string PaymentsView = "Payments.View";
    public const string PaymentsManage = "Payments.Manage";
    public const string PaymentsReverse = "Payments.Reverse";
    public const string MaterialsView = "Materials.View";
    public const string MaterialsManage = "Materials.Manage";
    public const string MaterialsViewCost = "Materials.ViewCost";
    public const string InventoryView = "Inventory.View";
    public const string InventoryManage = "Inventory.Manage";
    public const string ReportsView = "Reports.View";
    public const string UsersManage = "Users.Manage";
    public const string RolesManage = "Roles.Manage";
    public const string SettingsManage = "Settings.Manage";
    public const string AuditView = "Audit.View";

    /// <summary>Maximum length of a permission identifier (database column size).</summary>
    public const int MaxLength = 100;

    /// <summary>Every permission, in catalog order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        DashboardView,
        CustomersView,
        CustomersManage,
        ProductsView,
        ProductsManage,
        PricesView,
        PricesManage,
        PricesManageCustomerPrices,
        PricesOverride,
        OrdersView,
        OrdersCreate,
        OrdersEdit,
        OrdersUpdateStatus,
        OrdersAssign,
        OrdersCancel,
        OrdersReopen,
        AttachmentsView,
        AttachmentsManage,
        QuotationsView,
        QuotationsManage,
        QuotationsIssue,
        QuotationsCancel,
        InvoicesView,
        InvoicesCreate,
        InvoicesCancel,
        PaymentsView,
        PaymentsManage,
        PaymentsReverse,
        MaterialsView,
        MaterialsManage,
        MaterialsViewCost,
        InventoryView,
        InventoryManage,
        ReportsView,
        UsersManage,
        RolesManage,
        SettingsManage,
        AuditView,
    ];

    /// <summary>
    /// The capabilities that make a user an administrator (ADR 0003): together they let the user
    /// manage users and roles, and so restore any other access. The last active user holding both is
    /// protected. Role names play no part.
    /// </summary>
    public static IReadOnlyList<string> Administration { get; } = [UsersManage, RolesManage];

    private static readonly HashSet<string> Defined = new(All, StringComparer.Ordinal);

    /// <summary>Exact (case-sensitive) match against the catalog.</summary>
    public static bool IsDefined(string? permission) => permission is not null && Defined.Contains(permission);

    /// <summary>The catalog group, i.e. the part before the dot (<c>Orders</c> for <c>Orders.View</c>).</summary>
    public static string GroupOf(string permission)
    {
        ArgumentNullException.ThrowIfNull(permission);
        var dot = permission.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? permission : permission[..dot];
    }
}
