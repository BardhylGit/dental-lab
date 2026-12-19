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

/// <summary>
/// The inventory ledger and stock (T29, D017). Reading needs <c>Inventory.View</c>; recording a movement
/// needs <c>Inventory.Manage</c> and an <c>Idempotency-Key</c> header (a UUID). Movements are never edited
/// or deleted: corrections are new movements. Neither movements nor stock carry a cost or value.
/// </summary>
[ApiController]
[Route("api/inventory")]
public sealed class InventoryController(InventoryMovementService inventory, ProblemDetailsFactory problemDetailsFactory) : ControllerBase
{
    /// <summary>
    /// Movements, newest first, filtered server-side (<c>materialId</c>, <c>batchId</c>, <c>type</c>, <c>orderId</c>,
    /// inclusive <c>dateFrom</c>/<c>dateTo</c>) and paged.
    /// </summary>
    [HttpGet("movements")]
    [RequirePermission(Permissions.InventoryView)]
    public async Task<ActionResult<PagedResult<MovementResponse>>> ListMovements([FromQuery] PageRequest paging, [FromQuery] MovementListFilter filter, CancellationToken cancellationToken) =>
        Ok(await inventory.ListAsync(paging, filter, cancellationToken));

    [HttpGet("movements/{id:guid}")]
    [RequirePermission(Permissions.InventoryView)]
    public async Task<ActionResult<MovementResponse>> GetMovement(Guid id, CancellationToken cancellationToken) =>
        Result(await inventory.GetAsync(id, cancellationToken));

    /// <summary>
    /// Records a StockIn, StockOut or Adjustment atomically. A retry with the same <c>Idempotency-Key</c> returns
    /// the movement recorded first (201); the key with a different request is 409 <c>idempotency_key_reused</c>.
    /// 409 <c>insufficient_stock</c> / <c>insufficient_batch_stock</c> when stock would become negative.
    /// </summary>
    [HttpPost("movements")]
    [RequirePermission(Permissions.InventoryManage)]
    public async Task<ActionResult<MovementResponse>> RecordMovement(
        [FromHeader(Name = Orders.OrdersController.IdempotencyKeyHeader)] string? idempotencyKey, RecordMovementRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(idempotencyKey, out var key) || key == Guid.Empty)
        {
            return AdministrationResults.Problem(this, problemDetailsFactory, new AdministrationError(
                AdministrationFailure.Invalid, AdministrationErrorCodes.ValidationFailed, Orders.OrdersController.IdempotencyKeyHeader, "A UUID Idempotency-Key header is required."));
        }

        var result = await inventory.RecordAsync(key, request, CurrentUserAccess.RequiredUserId(HttpContext), cancellationToken);
        return result.Succeeded
            ? CreatedAtAction(nameof(GetMovement), new { id = result.Value!.Id }, result.Value)
            : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
    }

    /// <summary>Materials with their ledger stock and below-minimum flag, filtered server-side (<c>search</c>, <c>categoryId</c>, <c>isActive</c>, <c>belowMinimum</c>) and paged.</summary>
    [HttpGet("stock")]
    [RequirePermission(Permissions.InventoryView)]
    public async Task<ActionResult<PagedResult<StockResponse>>> ListStock([FromQuery] PageRequest paging, [FromQuery] StockListFilter filter, CancellationToken cancellationToken) =>
        Ok(await inventory.ListStockAsync(paging, filter, cancellationToken));

    /// <summary>One material's stock and the stock of each of its batches.</summary>
    [HttpGet("stock/{materialId:guid}")]
    [RequirePermission(Permissions.InventoryView)]
    public async Task<ActionResult<MaterialStockResponse>> GetStock(Guid materialId, CancellationToken cancellationToken) =>
        Result(await inventory.GetStockAsync(materialId, cancellationToken));

    private ActionResult<T> Result<T>(AdministrationResult<T> result) =>
        result.Succeeded ? result.Value! : AdministrationResults.Problem(this, problemDetailsFactory, result.Error!);
}

public static class InventoryConfiguration
{
    public static IServiceCollection AddDentalLabInventory(this IServiceCollection services)
    {
        services.AddScoped<MaterialService>();
        services.AddScoped<SupplierService>();
        services.AddScoped<InventoryMovementService>();
        return services;
    }
}
