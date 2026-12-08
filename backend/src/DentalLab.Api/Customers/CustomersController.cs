using DentalLab.Api.Identity;
using DentalLab.Application.Common;
using DentalLab.Application.Customers;
using DentalLab.Application.Identity;
using DentalLab.Infrastructure.Customers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Customers;

/// <summary>
/// Customers and their dentist contacts (T10, D001). Reading requires <c>Customers.View</c>, every
/// change <c>Customers.Manage</c>. Every change is audited. Dentist contacts are addressed only through
/// their own customer: a dentist id under another customer's id is a 404.
/// </summary>
[ApiController]
[Route("api/customers")]
public sealed class CustomersController(CustomerService customers, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>Customers ordered by name, filtered server-side (<c>search</c>, <c>isActive</c>, <c>currency</c>) and paged.</summary>
    [HttpGet]
    [RequirePermission(Permissions.CustomersView)]
    public async Task<ActionResult<PagedResult<CustomerSummaryResponse>>> List([FromQuery] PageRequest paging, [FromQuery] CustomerListFilter filter, CancellationToken cancellationToken) =>
        Ok(await customers.ListAsync(paging, filter, cancellationToken));

    /// <summary>The customer with its dentist contacts.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.CustomersView)]
    public async Task<ActionResult<CustomerResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await customers.GetAsync(id, cancellationToken));

    /// <summary>Creates an active customer. 409 <c>customer_business_identifier_taken</c> for a NIPT already in use.</summary>
    [HttpPost]
    [RequirePermission(Permissions.CustomersManage)]
    public async Task<ActionResult<CustomerResponse>> Create(CreateCustomerRequest request, CancellationToken cancellationToken)
    {
        var result = await customers.CreateAsync(request, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Replaces the customer's fields, including <c>isActive</c> (deactivation keeps the history; an
    /// inactive customer can't be used on new documents). 409 <c>concurrency_conflict</c> for a stale
    /// <c>version</c>, 409 <c>customer_business_identifier_taken</c> for a NIPT in use.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.CustomersManage)]
    public async Task<ActionResult<CustomerResponse>> Update(Guid id, UpdateCustomerRequest request, CancellationToken cancellationToken) =>
        Result(await customers.UpdateAsync(id, request, cancellationToken));

    /// <summary>Deletes a customer without history; 409 <c>customer_has_history</c> otherwise (deactivate it instead).</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.CustomersManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await customers.DeleteAsync(id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>The customer's dentist contacts ordered by name (optionally only active or inactive ones).</summary>
    [HttpGet("{customerId:guid}/dentists")]
    [RequirePermission(Permissions.CustomersView)]
    public async Task<ActionResult<IReadOnlyList<DentistResponse>>> ListDentists(Guid customerId, [FromQuery] bool? isActive, CancellationToken cancellationToken)
    {
        var result = await customers.ListDentistsAsync(customerId, isActive, cancellationToken);
        return result.Succeeded ? Ok(result.Value) : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    [HttpGet("{customerId:guid}/dentists/{dentistId:guid}")]
    [RequirePermission(Permissions.CustomersView)]
    public async Task<ActionResult<DentistResponse>> GetDentist(Guid customerId, Guid dentistId, CancellationToken cancellationToken) =>
        Result(await customers.GetDentistAsync(customerId, dentistId, cancellationToken));

    /// <summary>Adds an active dentist contact to the customer.</summary>
    [HttpPost("{customerId:guid}/dentists")]
    [RequirePermission(Permissions.CustomersManage)]
    public async Task<ActionResult<DentistResponse>> CreateDentist(Guid customerId, CreateDentistRequest request, CancellationToken cancellationToken)
    {
        var result = await customers.CreateDentistAsync(customerId, request, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(GetDentist), new { customerId, dentistId = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Replaces the contact's fields, including <c>isActive</c>. 409 <c>concurrency_conflict</c> for a stale <c>version</c>.</summary>
    [HttpPut("{customerId:guid}/dentists/{dentistId:guid}")]
    [RequirePermission(Permissions.CustomersManage)]
    public async Task<ActionResult<DentistResponse>> UpdateDentist(Guid customerId, Guid dentistId, UpdateDentistRequest request, CancellationToken cancellationToken) =>
        Result(await customers.UpdateDentistAsync(customerId, dentistId, request, cancellationToken));

    /// <summary>Deletes a contact without history; 409 <c>dentist_has_history</c> otherwise (deactivate it instead).</summary>
    [HttpDelete("{customerId:guid}/dentists/{dentistId:guid}")]
    [RequirePermission(Permissions.CustomersManage)]
    public async Task<IActionResult> DeleteDentist(Guid customerId, Guid dentistId, CancellationToken cancellationToken)
    {
        var result = await customers.DeleteDentistAsync(customerId, dentistId, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

public static class CustomersConfiguration
{
    public static IServiceCollection AddDentalLabCustomers(this IServiceCollection services)
    {
        services.AddScoped<CustomerService>();
        return services;
    }
}
