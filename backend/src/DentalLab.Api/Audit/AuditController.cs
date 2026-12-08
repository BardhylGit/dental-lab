using DentalLab.Api.Identity;
using DentalLab.Api.Logging;
using DentalLab.Application.Audit;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Audit;
using Microsoft.AspNetCore.Mvc;

namespace DentalLab.Api.Audit;

/// <summary>
/// The audit trail (T09): read-only, filtered server-side and paged. Requires <c>Audit.View</c>.
/// There is deliberately no endpoint to change or delete entries.
/// </summary>
[ApiController]
[Route("api/audit")]
[RequirePermission(Permissions.AuditView)]
public sealed class AuditController(AuditQueryService audit) : ControllerBase
{
    /// <summary>
    /// Entries newest first, filtered by time range (<c>from</c> inclusive, <c>to</c> exclusive), action, entity and actor.
    /// Price values are hidden without <c>Prices.View</c> (the caller's permissions on this request).
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<AuditEntryResponse>>> List([FromQuery] PageRequest paging, [FromQuery] AuditListFilter filter, CancellationToken cancellationToken)
    {
        var access = CurrentUserAccess.Get(HttpContext);
        return Ok(await audit.ListAsync(paging, filter, permission => access?.HasPermission(permission) == true, cancellationToken));
    }
}

/// <summary>The audit actor and correlation id of the current HTTP request.</summary>
internal sealed class HttpAuditContext(IHttpContextAccessor accessor) : IAuditContext
{
    public Guid? ActorUserId => Access?.UserId;

    public string? ActorUserName => Access?.UserName;

    public string? CorrelationId => accessor.HttpContext is { } context ? CorrelationIdMiddleware.Get(context) : null;

    private UserAccess? Access => accessor.HttpContext is { } context ? CurrentUserAccess.Get(context) : null;
}

public static class AuditConfiguration
{
    public static IServiceCollection AddDentalLabAudit(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddHttpContextAccessor();
        services.AddScoped<IAuditContext, HttpAuditContext>();
        services.AddScoped<AuditQueryService>();
        return services;
    }
}
