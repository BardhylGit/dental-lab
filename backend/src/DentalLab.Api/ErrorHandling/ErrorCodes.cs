namespace DentalLab.Api.ErrorHandling;

/// <summary>
/// Stable, machine-readable error codes returned in every ProblemDetails response as the
/// <c>code</c> extension. Clients branch on these, never on titles or messages.
/// Feature tasks may add more specific codes; existing codes never change meaning.
/// </summary>
public static class ErrorCodes
{
    public const string BadRequest = "bad_request";
    public const string ValidationFailed = "validation_failed";
    public const string Unauthorized = "unauthorized";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";
    public const string MethodNotAllowed = "method_not_allowed";
    public const string Conflict = "conflict";
    public const string ConcurrencyConflict = "concurrency_conflict";

    /// <summary>Login failed. Deliberately generic: unknown user, wrong password, inactive, login-disabled and locked out all look the same (T06).</summary>
    public const string InvalidCredentials = "invalid_credentials";

    /// <summary>A state-changing request had a missing, invalid or mismatched antiforgery token (ADR 0003).</summary>
    public const string AntiforgeryValidationFailed = "antiforgery_validation_failed";

    /// <summary>403: the user must change the password before using any other protected endpoint (T07).</summary>
    public const string PasswordChangeRequired = "password_change_required";

    /// <summary>409: the change would leave no active user holding Users.Manage and Roles.Manage (T07).</summary>
    public const string LastAdministrator = Application.Identity.AdministrationErrorCodes.LastAdministrator;

    /// <summary>409: a role that still has users can't be deleted (T07).</summary>
    public const string RoleInUse = Application.Identity.AdministrationErrorCodes.RoleInUse;

    /// <summary>409: another role already has this name (ignoring case) (T07).</summary>
    public const string RoleNameTaken = Application.Identity.AdministrationErrorCodes.RoleNameTaken;

    /// <summary>409: another user already has this user name (ignoring case) (T07).</summary>
    public const string UserNameTaken = Application.Identity.AdministrationErrorCodes.UserNameTaken;

    /// <summary>403: the change involves permissions the caller doesn't hold (permission-subset rule, T08 security fix).</summary>
    public const string PermissionDelegationForbidden = Application.Identity.AdministrationErrorCodes.PermissionDelegationForbidden;

    /// <summary>409: another customer already has this business identifier (NIPT) (T10).</summary>
    public const string CustomerBusinessIdentifierTaken = Application.Customers.CustomerErrorCodes.BusinessIdentifierTaken;

    /// <summary>409: the customer is referenced by other records and can't be deleted (T10).</summary>
    public const string CustomerHasHistory = Application.Customers.CustomerErrorCodes.CustomerHasHistory;

    /// <summary>409: the dentist contact is referenced by other records and can't be deleted (T10).</summary>
    public const string DentistHasHistory = Application.Customers.CustomerErrorCodes.DentistHasHistory;

    /// <summary>409: an inactive customer can't be used on a new document (T10).</summary>
    public const string CustomerInactive = Application.Customers.CustomerErrorCodes.CustomerInactive;

    /// <summary>409: an inactive dentist contact can't be used on a new document (T10).</summary>
    public const string DentistInactive = Application.Customers.CustomerErrorCodes.DentistInactive;

    /// <summary>409: another product already has this code (T12).</summary>
    public const string ProductCodeTaken = Application.Catalog.CatalogErrorCodes.ProductCodeTaken;

    /// <summary>409: another product category already has this name (T12).</summary>
    public const string CategoryNameTaken = Application.Catalog.CatalogErrorCodes.CategoryNameTaken;

    /// <summary>409: the category still has products (T12).</summary>
    public const string CategoryInUse = Application.Catalog.CatalogErrorCodes.CategoryInUse;

    /// <summary>409: the product is referenced by other records and can't be deleted (T12).</summary>
    public const string ProductHasHistory = Application.Catalog.CatalogErrorCodes.ProductHasHistory;

    /// <summary>409: an inactive product can't be used on a new document (T12).</summary>
    public const string ProductInactive = Application.Catalog.CatalogErrorCodes.ProductInactive;

    /// <summary>409: the customer already has a price for the product in the currency (T13).</summary>
    public const string CustomerPriceExists = Application.Catalog.PricingErrorCodes.CustomerPriceExists;

    /// <summary>409: no customer or standard price in the document currency (T13, price resolution).</summary>
    public const string PriceMissing = Application.Catalog.PricingErrorCodes.PriceMissing;

    /// <summary>403: a manual unit price needs Prices.Override (T13, price resolution).</summary>
    public const string PriceOverrideForbidden = Application.Catalog.PricingErrorCodes.PriceOverrideForbidden;

    /// <summary>409: a user newly assigned to an order is inactive (T15).</summary>
    public const string AssigneeInactive = Application.Orders.OrderErrorCodes.AssigneeInactive;

    /// <summary>409: the Idempotency-Key was already used for a different order request or by another user (T15).</summary>
    public const string IdempotencyKeyReused = Application.Orders.OrderErrorCodes.IdempotencyKeyReused;

    /// <summary>409: the order lifecycle doesn't allow this status change from the current status (T16).</summary>
    public const string OrderTransitionNotAllowed = Application.Orders.OrderErrorCodes.TransitionNotAllowed;

    /// <summary>409: the order's status doesn't allow this edit (T16).</summary>
    public const string OrderNotEditable = Application.Orders.OrderErrorCodes.NotEditable;

    /// <summary>415: the attachment's file extension is not on the allowlist (T18).</summary>
    public const string AttachmentTypeNotAllowed = Application.Orders.AttachmentErrorCodes.TypeNotAllowed;

    /// <summary>400: the attachment's content doesn't match the format of its extension, or it is empty (T18).</summary>
    public const string AttachmentContentInvalid = Application.Orders.AttachmentErrorCodes.ContentInvalid;

    /// <summary>404: the attachment's stored file is missing (T18; logged as an integrity problem).</summary>
    public const string AttachmentFileMissing = Application.Orders.AttachmentErrorCodes.FileMissing;

    public const string PayloadTooLarge = "payload_too_large";
    public const string UnsupportedMediaType = "unsupported_media_type";
    public const string TooManyRequests = "too_many_requests";
    public const string InternalError = "internal_error";
    public const string ServiceUnavailable = "service_unavailable";
    public const string Error = "error";

    /// <summary>The default code for an HTTP status when no more specific code was set.</summary>
    public static string ForStatus(int? status, bool isValidationProblem) => status switch
    {
        400 when isValidationProblem => ValidationFailed,
        400 => BadRequest,
        401 => Unauthorized,
        403 => Forbidden,
        404 => NotFound,
        405 => MethodNotAllowed,
        409 => Conflict,
        413 => PayloadTooLarge,
        415 => UnsupportedMediaType,
        429 => TooManyRequests,
        503 => ServiceUnavailable,
        >= 500 => InternalError,
        _ => Error,
    };
}
