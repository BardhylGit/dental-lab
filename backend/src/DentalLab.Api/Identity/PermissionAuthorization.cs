using DentalLab.Api.ErrorHandling;
using DentalLab.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace DentalLab.Api.Identity;

/// <summary>
/// Requires a permission from the catalog (D026). With several permissions, any one of them is
/// enough. The permissions are checked against the user's role as read from the database on this
/// request; role names are never used.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class RequirePermissionAttribute : AuthorizeAttribute
{
    public const string PolicyPrefix = "Permission:";

    public RequirePermissionAttribute(params string[] permissions)
        : base(PolicyPrefix + string.Join('|', permissions))
    {
        Permissions = permissions;
    }

    public IReadOnlyList<string> Permissions { get; }
}

/// <summary>
/// Marks the few endpoints a user with <c>MustChangePassword</c> may still call (<c>GET /api/auth/me</c>,
/// <c>POST /api/auth/change-password</c>). Every other protected endpoint returns 403
/// <c>password_change_required</c> until the password is changed. Account-state checks still apply.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AllowWhilePasswordChangeRequiredAttribute : Attribute;

/// <summary>The user's role grants at least one of <see cref="AnyOf"/>.</summary>
public sealed record PermissionRequirement(IReadOnlyList<string> AnyOf) : IAuthorizationRequirement;

/// <summary>The user doesn't have to change the password first (or the endpoint allows it).</summary>
public sealed class PasswordChangeCompletedRequirement : IAuthorizationRequirement
{
    public static PasswordChangeCompletedRequirement Instance { get; } = new();

    private PasswordChangeCompletedRequirement()
    {
    }
}

/// <summary>Authorization policies, handlers and default deny (ADR 0003, T07).</summary>
public static class PermissionAuthorization
{
    /// <summary>
    /// Applied to every controller action that declares neither a policy (<c>[Authorize]</c>,
    /// <see cref="RequirePermissionAttribute"/>) nor <c>[AllowAnonymous]</c>: deny by default.
    /// </summary>
    public const string DenyUndeclaredPolicy = "DenyUndeclared";

    public static IServiceCollection AddDentalLabAuthorization(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddAuthorization(options =>
        {
            // [Authorize] alone: a valid session (checked against the database on every request) and no pending password change.
            options.DefaultPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(PasswordChangeCompletedRequirement.Instance)
                .Build();
            options.AddPolicy(DenyUndeclaredPolicy, policy => policy.RequireAuthenticatedUser().RequireAssertion(_ => false));
        });
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddSingleton<IAuthorizationHandler, PermissionHandler>();
        services.AddSingleton<IAuthorizationHandler, PasswordChangeCompletedHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ProblemDetailsAuthorizationResultHandler>();
        return services;
    }

    /// <summary>Adds <see cref="DenyUndeclaredPolicy"/> to actions without any authorization declaration.</summary>
    public static void AddDentalLabDefaultDeny(this MvcOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Conventions.Add(new DenyUndeclaredEndpointsConvention());
    }

    internal static HttpContext? HttpContextOf(AuthorizationHandlerContext context) => context.Resource switch
    {
        HttpContext httpContext => httpContext,
        AuthorizationFilterContext filterContext => filterContext.HttpContext,
        _ => null,
    };

    /// <summary>Builds <c>Permission:A|B</c> policies on demand; everything else goes to the default provider.</summary>
    private sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
    {
        public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
        {
            if (!policyName.StartsWith(RequirePermissionAttribute.PolicyPrefix, StringComparison.Ordinal))
            {
                return await base.GetPolicyAsync(policyName);
            }

            var permissions = policyName[RequirePermissionAttribute.PolicyPrefix.Length..].Split('|');
            if (permissions.Length == 0 || !permissions.All(Permissions.IsDefined))
            {
                // A programming error (an identifier outside the catalog); an architecture test prevents it.
                throw new InvalidOperationException($"'{policyName}' names a permission that isn't in the catalog.");
            }

            return new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(PasswordChangeCompletedRequirement.Instance, new PermissionRequirement(permissions))
                .Build();
        }
    }

    private sealed class PermissionHandler : AuthorizationHandler<PermissionRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
        {
            var httpContext = HttpContextOf(context);
            var access = httpContext is null ? null : CurrentUserAccess.Get(httpContext);
            if (access is not null && requirement.AnyOf.Any(access.HasPermission))
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class PasswordChangeCompletedHandler : AuthorizationHandler<PasswordChangeCompletedRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PasswordChangeCompletedRequirement requirement)
        {
            var httpContext = HttpContextOf(context);
            var access = httpContext is null ? null : CurrentUserAccess.Get(httpContext);
            if (access is null)
            {
                return Task.CompletedTask;
            }

            if (!access.MustChangePassword
                || httpContext!.GetEndpoint()?.Metadata.GetMetadata<AllowWhilePasswordChangeRequiredAttribute>() is not null)
            {
                context.Succeed(requirement);
            }
            else
            {
                context.Fail(new AuthorizationFailureReason(this, ErrorCodes.PasswordChangeRequired));
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>403 with code <c>password_change_required</c> for that failure; the standard handling otherwise.</summary>
    private sealed class ProblemDetailsAuthorizationResultHandler(IProblemDetailsService problemDetails) : IAuthorizationMiddlewareResultHandler
    {
        private readonly AuthorizationMiddlewareResultHandler _default = new();

        public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (authorizeResult.Forbidden
                && authorizeResult.AuthorizationFailure?.FailureReasons.Any(reason => reason.Message == ErrorCodes.PasswordChangeRequired) == true)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                var problem = new ProblemDetails { Status = StatusCodes.Status403Forbidden };
                problem.Extensions["code"] = ErrorCodes.PasswordChangeRequired;
                await problemDetails.WriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
                return;
            }

            await _default.HandleAsync(next, context, policy, authorizeResult);
        }
    }

    private sealed class DenyUndeclaredEndpointsConvention : IApplicationModelConvention
    {
        public void Apply(ApplicationModel application)
        {
            foreach (var controller in application.Controllers)
            {
                var controllerDeclares = controller.Attributes.Any(IsDeclaration);
                foreach (var action in controller.Actions.Where(action => !controllerDeclares && !action.Attributes.Any(IsDeclaration)))
                {
                    foreach (var selector in action.Selectors)
                    {
                        selector.EndpointMetadata.Add(new AuthorizeAttribute(DenyUndeclaredPolicy));
                    }
                }
            }
        }

        private static bool IsDeclaration(object attribute) => attribute is IAuthorizeData or IAllowAnonymous;
    }
}

/// <summary>
/// The current user's <see cref="UserAccess"/>, loaded from the database once per request while the
/// session cookie is validated. Valid only for the current request; never cached.
/// </summary>
public static class CurrentUserAccess
{
    private static readonly object Key = new();

    public static UserAccess? Get(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.TryGetValue(Key, out var value) ? value as UserAccess : null;
    }

    /// <summary>
    /// The signed-in user's id, for actions behind a permission policy (the policy guarantees a
    /// loaded <see cref="UserAccess"/>).
    /// </summary>
    public static Guid RequiredUserId(HttpContext context) =>
        Get(context)?.UserId ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");

    internal static void Set(HttpContext context, UserAccess access) => context.Items[Key] = access;
}
