using DentalLab.Api.Identity;
using DentalLab.Application.Identity;
using DentalLab.Application.Reporting;
using DentalLab.Infrastructure.Reporting;
using Microsoft.AspNetCore.Mvc;

namespace DentalLab.Api.Reporting;

/// <summary>
/// The dashboard (T31). Requires <c>Dashboard.View</c>; each section also needs the permissions that show
/// the same data elsewhere: order indicators <c>Orders.View</c>; invoiced amounts <c>Invoices.View</c> and
/// <c>Prices.View</c>; collected and outstanding amounts <c>Payments.View</c> and <c>Prices.View</c>.
/// Sections the caller may not see are omitted and never computed. Read-only.
/// </summary>
[ApiController]
[Route("api/dashboard")]
public sealed class DashboardController(DashboardService dashboard) : ControllerBase
{
    [HttpGet]
    [RequirePermission(Permissions.DashboardView)]
    public async Task<ActionResult<DashboardResponse>> Get(CancellationToken cancellationToken)
    {
        var access = CurrentUserAccess.Get(HttpContext) ?? throw new InvalidOperationException("No signed-in user on an endpoint that requires one.");
        var caller = new DashboardCaller(
            access.HasPermission(Permissions.OrdersView),
            access.HasPermission(Permissions.InvoicesView),
            access.HasPermission(Permissions.PaymentsView),
            access.HasPermission(Permissions.PricesView));
        return Ok(await dashboard.GetAsync(caller, cancellationToken));
    }
}

public static class ReportingConfiguration
{
    public static IServiceCollection AddDentalLabReporting(this IServiceCollection services)
    {
        services.AddScoped<DashboardService>();
        return services;
    }
}
