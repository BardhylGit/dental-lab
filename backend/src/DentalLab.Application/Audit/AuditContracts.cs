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

    public static IReadOnlyList<string> All { get; } = [User, Role, Settings, Customer, Dentist, ProductCategory, Product];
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
