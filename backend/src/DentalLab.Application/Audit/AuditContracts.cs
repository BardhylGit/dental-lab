using FluentValidation;

namespace DentalLab.Application.Audit;

/// <summary>
/// Who is acting and under which request, for the audit trail (T09). The API supplies it from the
/// signed-in user (read from the database on this request) and the request's correlation id. Outside
/// an HTTP request (the <c>bootstrap-admin</c> command) every value is null.
/// </summary>
public interface IAuditContext
{
    Guid? ActorUserId { get; }

    /// <summary>The actor's user name at the time of the event (kept even if the user is renamed or deactivated later).</summary>
    string? ActorUserName { get; }

    string? CorrelationId { get; }
}

/// <summary>Stable audit action identifiers (<c>{entity}.{event}</c>). Existing values never change meaning.</summary>
public static class AuditActions
{
    public const string LoginSucceeded = "auth.login_succeeded";
    public const string LoginFailed = "auth.login_failed";
    public const string Logout = "auth.logout";
    public const string PasswordChanged = "auth.password_changed";

    public const string UserCreated = "user.created";
    public const string UserUpdated = "user.updated";
    public const string UserPasswordReset = "user.password_reset";

    public const string RoleCreated = "role.created";
    public const string RoleUpdated = "role.updated";
    public const string RoleDeleted = "role.deleted";

    public const string SettingsUpdated = "settings.updated";
    public const string SettingsLogoChanged = "settings.logo_changed";
    public const string SettingsLogoRemoved = "settings.logo_removed";

    public const string CustomerCreated = "customer.created";
    public const string CustomerUpdated = "customer.updated";
    public const string CustomerDeleted = "customer.deleted";

    public const string DentistCreated = "dentist.created";
    public const string DentistUpdated = "dentist.updated";
    public const string DentistDeleted = "dentist.deleted";

    public const string ProductCategoryCreated = "product_category.created";
    public const string ProductCategoryUpdated = "product_category.updated";
    public const string ProductCategoryDeleted = "product_category.deleted";

    public const string ProductCreated = "product.created";
    public const string ProductUpdated = "product.updated";
    public const string ProductDeleted = "product.deleted";
    public const string ProductPricesUpdated = "product.prices_updated";

    public const string CustomerPriceCreated = "customer_price.created";
    public const string CustomerPriceUpdated = "customer_price.updated";
    public const string CustomerPriceDeleted = "customer_price.deleted";

    public const string OrderCreated = "order.created";
    public const string OrderUpdated = "order.updated";
    public const string OrderItemsUpdated = "order.items_updated";
    public const string OrderAssignmentsUpdated = "order.assignments_updated";
    public const string OrderStatusChanged = "order.status_changed";
    public const string OrderCancelled = "order.cancelled";
    public const string OrderReopened = "order.reopened";

    public const string OrderAttachmentAdded = "order_attachment.added";
    public const string OrderAttachmentRemoved = "order_attachment.removed";

    public const string QuotationCreated = "quotation.created";
    public const string QuotationUpdated = "quotation.updated";
    public const string QuotationItemsUpdated = "quotation.items_updated";
    public const string QuotationIssued = "quotation.issued";
    public const string QuotationCancelled = "quotation.cancelled";
    public const string QuotationConverted = "quotation.converted";

    public const string InvoiceCreated = "invoice.created";
    public const string InvoiceUpdated = "invoice.updated";
    public const string InvoiceItemsUpdated = "invoice.items_updated";
    public const string InvoiceOrdersUpdated = "invoice.orders_updated";
    public const string InvoiceIssued = "invoice.issued";

    /// <summary>T24: a draft or issued invoice was cancelled (reason, number, released orders; no amounts).</summary>
    public const string InvoiceCancelled = "invoice.cancelled";

    /// <summary>T26: a payment was recorded and allocated (amounts protected by <c>Prices.View</c>).</summary>
    public const string PaymentRecorded = "payment.recorded";

    /// <summary>T26: a payment was reversed with a reason (no amounts).</summary>
    public const string PaymentReversed = "payment.reversed";

    public const string MaterialCategoryCreated = "material_category.created";
    public const string MaterialCategoryUpdated = "material_category.updated";
    public const string MaterialCategoryDeleted = "material_category.deleted";

    public const string SupplierCreated = "supplier.created";
    public const string SupplierUpdated = "supplier.updated";
    public const string SupplierDeleted = "supplier.deleted";

    /// <summary>T28: material data (never the cost, which has its own action).</summary>
    public const string MaterialCreated = "material.created";
    public const string MaterialUpdated = "material.updated";
    public const string MaterialDeleted = "material.deleted";

    /// <summary>T28: the material's cost was set, changed or removed (values protected by <c>Materials.ViewCost</c>).</summary>
    public const string MaterialCostUpdated = "material.cost_updated";

    public const string MaterialBatchCreated = "material_batch.created";
    public const string MaterialBatchUpdated = "material_batch.updated";
    public const string MaterialBatchDeleted = "material_batch.deleted";

    /// <summary>T29: an inventory movement was recorded (quantities only; movements carry no cost).</summary>
    public const string InventoryMovementRecorded = "inventory_movement.recorded";

    public static IReadOnlyList<string> All { get; } =
    [
        LoginSucceeded, LoginFailed, Logout, PasswordChanged,
        UserCreated, UserUpdated, UserPasswordReset,
        RoleCreated, RoleUpdated, RoleDeleted,
        SettingsUpdated, SettingsLogoChanged, SettingsLogoRemoved,
        CustomerCreated, CustomerUpdated, CustomerDeleted,
        DentistCreated, DentistUpdated, DentistDeleted,
        ProductCategoryCreated, ProductCategoryUpdated, ProductCategoryDeleted,
        ProductCreated, ProductUpdated, ProductDeleted, ProductPricesUpdated,
        CustomerPriceCreated, CustomerPriceUpdated, CustomerPriceDeleted,
        OrderCreated, OrderUpdated, OrderItemsUpdated, OrderAssignmentsUpdated,
        OrderStatusChanged, OrderCancelled, OrderReopened,
        OrderAttachmentAdded, OrderAttachmentRemoved,
        QuotationCreated, QuotationUpdated, QuotationItemsUpdated, QuotationIssued, QuotationCancelled, QuotationConverted,
        InvoiceCreated, InvoiceUpdated, InvoiceItemsUpdated, InvoiceOrdersUpdated, InvoiceIssued, InvoiceCancelled,
        PaymentRecorded, PaymentReversed,
        MaterialCategoryCreated, MaterialCategoryUpdated, MaterialCategoryDeleted,
        SupplierCreated, SupplierUpdated, SupplierDeleted,
        MaterialCreated, MaterialUpdated, MaterialDeleted, MaterialCostUpdated,
        MaterialBatchCreated, MaterialBatchUpdated, MaterialBatchDeleted,
        InventoryMovementRecorded,
    ];
}

/// <summary>Audited entity types.</summary>
public static class AuditEntityTypes
{
    public const string User = "user";
    public const string Role = "role";
    public const string Settings = "settings";
    public const string Customer = "customer";
    public const string Dentist = "dentist";
    public const string ProductCategory = "product_category";
    public const string Product = "product";
    public const string CustomerPrice = "customer_price";
    public const string Order = "order";
    public const string OrderAttachment = "order_attachment";
    public const string Quotation = "quotation";
    public const string Invoice = "invoice";
    public const string Payment = "payment";
    public const string MaterialCategory = "material_category";
    public const string Supplier = "supplier";
    public const string Material = "material";
    public const string MaterialBatch = "material_batch";
    public const string InventoryMovement = "inventory_movement";

    public static IReadOnlyList<string> All { get; } =
        [User, Role, Settings, Customer, Dentist, ProductCategory, Product, CustomerPrice, Order, OrderAttachment, Quotation, Invoice, Payment,
         MaterialCategory, Supplier, Material, MaterialBatch, InventoryMovement];
}

/// <summary>
/// Audit values that need a permission beyond <c>Audit.View</c> (T12 correction): the database keeps the
/// complete entry, and the API response hides the protected values from callers without that permission,
/// using the caller's current permissions: prices and amounts (<c>Prices.View</c>) and, since T28,
/// material costs (<c>Materials.ViewCost</c>, only in <see cref="AuditActions.MaterialCostUpdated"/>; the
/// other material actions never carry a cost).
/// </summary>
public static class AuditValueProtection
{
    /// <summary>Identifying, non-monetary fields that stay visible in a protected entry (only plain values; objects are hidden).</summary>
    private static readonly HashSet<string> VisibleFields = new(StringComparer.Ordinal)
    {
        "customerId", "productId", "productCode", "currency",
        "number", "dentistId", "itemCount", "assigneeCount", "addedCount", "removedCount", "changedCount",
        "sourceOrderId", "sourceOrderNumber", "issueDate",
        "sourceQuotationId", "sourceQuotationNumber", "orderId", "orderNumber",
        "kind", "orderCount", "orderNumbers",
        "method", "paymentDate", "allocationCount", "invoiceNumbers",
    };

    /// <summary>The permission needed to see the values of <paramref name="action"/>, or null when Audit.View suffices.</summary>
    public static string? RequiredPermission(string action) => action switch
    {
        AuditActions.ProductPricesUpdated
            or AuditActions.CustomerPriceCreated
            or AuditActions.CustomerPriceUpdated
            or AuditActions.CustomerPriceDeleted
            or AuditActions.OrderCreated
            or AuditActions.OrderItemsUpdated
            or AuditActions.QuotationCreated
            or AuditActions.QuotationItemsUpdated
            or AuditActions.QuotationIssued
            or AuditActions.InvoiceCreated
            or AuditActions.InvoiceItemsUpdated
            or AuditActions.InvoiceOrdersUpdated
            or AuditActions.InvoiceIssued
            or AuditActions.PaymentRecorded => Identity.Permissions.PricesView,
        AuditActions.MaterialCostUpdated => Identity.Permissions.MaterialsViewCost,
        _ => null,
    };

    /// <summary>
    /// The changes as the caller may see them. When the caller lacks the required permission, only the
    /// identifying fields keep their values; every other field <c>x</c> becomes <c>"xChanged": true</c>
    /// (the convention for values recorded only as "changed"), so the event stays visible without amounts.
    /// Unknown fields are hidden by default.
    /// </summary>
    public static string? ForCaller(string action, string? changes, Func<string, bool> hasPermission)
    {
        ArgumentNullException.ThrowIfNull(hasPermission);

        if (changes is null || RequiredPermission(action) is not { } permission || hasPermission(permission))
        {
            return changes;
        }

        if (System.Text.Json.Nodes.JsonNode.Parse(changes) is not System.Text.Json.Nodes.JsonObject original)
        {
            return null;
        }

        var redacted = new System.Text.Json.Nodes.JsonObject();
        foreach (var (key, value) in original)
        {
            if (VisibleFields.Contains(key) && value is System.Text.Json.Nodes.JsonValue)
            {
                redacted[key] = value.DeepClone();
            }
            else
            {
                redacted[key + "Changed"] = true;
            }
        }

        return redacted.ToJsonString();
    }
}

/// <summary>Filters for <c>GET /api/audit</c> (bound from the query string next to the paging parameters).</summary>
public sealed record AuditListFilter
{
    /// <summary>Inclusive lower bound (UTC).</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Exclusive upper bound (UTC).</summary>
    public DateTimeOffset? To { get; init; }

    public string? Action { get; init; }

    public string? EntityType { get; init; }

    public string? EntityId { get; init; }

    public Guid? ActorUserId { get; init; }
}

/// <summary>
/// An audit entry (<c>GET /api/audit</c>). <see cref="Changes"/> is a JSON object with only the
/// values needed to understand the change; it never contains passwords, hashes, security stamps,
/// tokens or secrets.
/// </summary>
public sealed record AuditEntryResponse(
    long Id,
    DateTime OccurredAt,
    Guid? ActorUserId,
    string? ActorUserName,
    string Action,
    string EntityType,
    string? EntityId,
    string? CorrelationId,
    string? Changes);

public sealed class AuditListFilterValidator : AbstractValidator<AuditListFilter>
{
    public const int MaxFilterLength = 64;

    public AuditListFilterValidator()
    {
        RuleFor(filter => filter.Action).MaximumLength(MaxFilterLength);
        RuleFor(filter => filter.EntityType).MaximumLength(MaxFilterLength);
        RuleFor(filter => filter.EntityId).MaximumLength(MaxFilterLength);
        RuleFor(filter => filter.To).GreaterThan(filter => filter.From).When(filter => filter.From is not null && filter.To is not null)
            .WithMessage("'to' must be later than 'from'.");
    }
}
