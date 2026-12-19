using DentalLab.Api.Identity;
using DentalLab.Application.Common;
using DentalLab.Application.Identity;
using DentalLab.Application.Inventory;
using DentalLab.Infrastructure.Inventory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace DentalLab.Api.Inventory;

/// <summary>Material categories (T28). Reading requires <c>Materials.View</c>, changes <c>Materials.Manage</c>. Every change is audited.</summary>
[ApiController]
[Route("api/material-categories")]
public sealed class MaterialCategoriesController(MaterialService materials, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>All categories ordered by name, with their number of materials.</summary>
    [HttpGet]
    [RequirePermission(Permissions.MaterialsView)]
    public async Task<ActionResult<IReadOnlyList<MaterialCategoryResponse>>> List(CancellationToken cancellationToken) =>
        Ok(await materials.ListCategoriesAsync(cancellationToken));

    /// <summary>409 <c>material_category_name_taken</c> when another category has the name (ignoring case).</summary>
    [HttpPost]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<MaterialCategoryResponse>> Create(CreateMaterialCategoryRequest request, CancellationToken cancellationToken)
    {
        var result = await materials.CreateCategoryAsync(request, cancellationToken);
        return result.Succeeded
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Renames the category. 409 <c>concurrency_conflict</c> for a stale <c>version</c>.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<MaterialCategoryResponse>> Update(Guid id, UpdateMaterialCategoryRequest request, CancellationToken cancellationToken)
    {
        var result = await materials.UpdateCategoryAsync(id, request, cancellationToken);
        return result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Deletes a category without materials; 409 <c>material_category_in_use</c> otherwise.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await materials.DeleteCategoryAsync(id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }
}

/// <summary>Suppliers of materials (T28). Reading requires <c>Materials.View</c>, changes <c>Materials.Manage</c>. Every change is audited.</summary>
[ApiController]
[Route("api/suppliers")]
public sealed class SuppliersController(SupplierService suppliers, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>Suppliers ordered by name, filtered server-side (<c>search</c>, <c>isActive</c>) and paged.</summary>
    [HttpGet]
    [RequirePermission(Permissions.MaterialsView)]
    public async Task<ActionResult<PagedResult<SupplierResponse>>> List([FromQuery] PageRequest paging, [FromQuery] SupplierListFilter filter, CancellationToken cancellationToken) =>
        Ok(await suppliers.ListAsync(paging, filter, cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.MaterialsView)]
    public async Task<ActionResult<SupplierResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await suppliers.GetAsync(id, cancellationToken));

    /// <summary>Creates an active supplier. 409 <c>supplier_name_taken</c> for a name in use (ignoring case).</summary>
    [HttpPost]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<SupplierResponse>> Create(CreateSupplierRequest request, CancellationToken cancellationToken)
    {
        var result = await suppliers.CreateAsync(request, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Replaces the supplier's data, including <c>isActive</c>. 409 <c>concurrency_conflict</c> or <c>supplier_name_taken</c>.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<SupplierResponse>> Update(Guid id, UpdateSupplierRequest request, CancellationToken cancellationToken) =>
        Result(await suppliers.UpdateAsync(id, request, cancellationToken));

    /// <summary>Deletes a supplier without history; 409 <c>supplier_has_history</c> otherwise (deactivate it instead).</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await suppliers.DeleteAsync(id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

/// <summary>
/// Materials (T28, D017). Material data requires <c>Materials.View</c> to read and <c>Materials.Manage</c>
/// to change. The optional cost appears in responses only for callers with <c>Materials.ViewCost</c>, and is
/// changed only through <see cref="MaterialCostController"/>. There is no stock or movement here (T29).
/// </summary>
[ApiController]
[Route("api/materials")]
public sealed class MaterialsController(MaterialService materials, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>Materials ordered by name, filtered server-side (<c>search</c>, <c>categoryId</c>, <c>supplierId</c>, <c>isActive</c>) and paged.</summary>
    [HttpGet]
    [RequirePermission(Permissions.MaterialsView)]
    public async Task<ActionResult<PagedResult<MaterialResponse>>> List([FromQuery] PageRequest paging, [FromQuery] MaterialListFilter filter, CancellationToken cancellationToken) =>
        Ok(await materials.ListAsync(paging, filter, CanSeeCost(), cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.MaterialsView)]
    public async Task<ActionResult<MaterialResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await materials.GetAsync(id, CanSeeCost(), cancellationToken));

    /// <summary>Creates an active material without a cost. 409 <c>material_code_taken</c> or <c>supplier_inactive</c>.</summary>
    [HttpPost]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<MaterialResponse>> Create(CreateMaterialRequest request, CancellationToken cancellationToken)
    {
        var result = await materials.CreateAsync(request, CanSeeCost(), cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>
    /// Replaces the material data, including <c>isActive</c> and <c>tracksBatches</c>. 409
    /// <c>concurrency_conflict</c>, <c>material_code_taken</c>, <c>supplier_inactive</c> or
    /// <c>material_has_batches</c> (turning batch tracking off while batches exist).
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<MaterialResponse>> Update(Guid id, UpdateMaterialRequest request, CancellationToken cancellationToken) =>
        Result(await materials.UpdateAsync(id, request, CanSeeCost(), cancellationToken));

    /// <summary>Deletes a material without history; 409 <c>material_has_history</c> otherwise (deactivate it instead).</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await materials.DeleteAsync(id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>The cost is shown only with <c>Materials.ViewCost</c> (read from the database on this request).</summary>
    private bool CanSeeCost() => CurrentUserAccess.Get(HttpContext)?.HasPermission(Permissions.MaterialsViewCost) == true;

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

/// <summary>
/// The optional, informational cost of a material (D017). Changing it requires <c>Materials.ViewCost</c>
/// (class) and <c>Materials.Manage</c> (action): nobody changes a cost they can't see.
/// </summary>
[ApiController]
[Route("api/materials/{id:guid}/cost")]
[RequirePermission(Permissions.MaterialsViewCost)]
public sealed class MaterialCostController(MaterialService materials, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>
    /// Sets the cost (<c>amount</c> and <c>currency</c>, in the currency's scale: ALL whole, EUR 2 decimals)
    /// or removes it (both null). 409 <c>concurrency_conflict</c> for a stale material <c>version</c>.
    /// </summary>
    [HttpPut]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<MaterialResponse>> Update(Guid id, UpdateMaterialCostRequest request, CancellationToken cancellationToken)
    {
        var result = await materials.UpdateCostAsync(id, request, cancellationToken);
        return result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }
}

/// <summary>
/// Batches (lot and optional expiry date) of a batch-tracked material (T28, D017), under the material.
/// Reading requires <c>Materials.View</c>, changes <c>Materials.Manage</c>. Every change is audited.
/// </summary>
[ApiController]
[Route("api/materials/{materialId:guid}/batches")]
public sealed class MaterialBatchesController(MaterialService materials, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>The material's batches by expiry date (without expiry last), then lot number; optional <c>isActive</c> filter.</summary>
    [HttpGet]
    [RequirePermission(Permissions.MaterialsView)]
    public async Task<ActionResult<IReadOnlyList<MaterialBatchResponse>>> List(Guid materialId, [FromQuery] MaterialBatchListFilter filter, CancellationToken cancellationToken) =>
        Result(await materials.ListBatchesAsync(materialId, filter, cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permissions.MaterialsView)]
    public async Task<ActionResult<MaterialBatchResponse>> Get(Guid materialId, Guid id, CancellationToken cancellationToken) =>
        Result(await materials.GetBatchAsync(materialId, id, cancellationToken));

    /// <summary>Records an active batch. 409 <c>material_not_batch_tracked</c> or <c>batch_lot_taken</c>.</summary>
    [HttpPost]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<MaterialBatchResponse>> Create(Guid materialId, CreateMaterialBatchRequest request, CancellationToken cancellationToken)
    {
        var result = await materials.CreateBatchAsync(materialId, request, cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(Get), new { materialId, id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Changes the lot number, expiry date or <c>isActive</c>. 409 <c>concurrency_conflict</c> or <c>batch_lot_taken</c>.</summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<ActionResult<MaterialBatchResponse>> Update(Guid materialId, Guid id, UpdateMaterialBatchRequest request, CancellationToken cancellationToken) =>
        Result(await materials.UpdateBatchAsync(materialId, id, request, cancellationToken));

    /// <summary>Deletes a batch without history; 409 <c>batch_has_history</c> otherwise (deactivate it instead).</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.MaterialsManage)]
    public async Task<IActionResult> Delete(Guid materialId, Guid id, CancellationToken cancellationToken)
    {
        var result = await materials.DeleteBatchAsync(materialId, id, cancellationToken);
        return result.Succeeded ? NoContent() : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

public static class InventoryConfiguration
{
    public static IServiceCollection AddDentalLabInventory(this IServiceCollection services)
    {
        services.AddScoped<MaterialService>();
        services.AddScoped<SupplierService>();
        return services;
    }
}
