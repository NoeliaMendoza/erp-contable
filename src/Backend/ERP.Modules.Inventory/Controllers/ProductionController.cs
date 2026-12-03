using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Inventory.Controllers;

[Route(ApiRoutes.V1 + "/production")]
[Tags("Production")]
public sealed class ProductionController(ProductionRecipeService recipes, ProductionOrderService orders) : ApiControllerBase
{
    [HttpGet("options")]
    [RequirePermission(InventoryPermissions.ProductionRead)]
    public Task<ProductionOptionsResponse> Options(CancellationToken ct) => recipes.OptionsAsync(ct);

    [HttpGet("recipes")]
    [RequirePermission(InventoryPermissions.ProductionRead)]
    public Task<PagedResult<ProductionRecipeResponse>> Recipes([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, [FromQuery] bool? isActive = null, [FromQuery] Guid? familyId = null, CancellationToken ct = default) =>
        recipes.ListAsync(new PageRequest(page, pageSize, search), isActive, familyId, ct);

    [HttpGet("recipes/{id:guid}")]
    [RequirePermission(InventoryPermissions.ProductionRead)]
    public Task<ProductionRecipeResponse> Recipe(Guid id, CancellationToken ct) => recipes.GetAsync(id, ct);

    [HttpPost("recipes")]
    [RequirePermission(InventoryPermissions.ProductionWrite)]
    public async Task<IActionResult> CreateRecipe(SaveProductionRecipeRequest request, CancellationToken ct)
    {
        var result = await recipes.SaveAsync(null, request, ct);
        return result.AlreadyProcessed ? Ok(result) : CreatedAtAction(nameof(Recipe), new { id = result.Id }, result);
    }

    [HttpPost("recipes/{id:guid}/versions")]
    [RequirePermission(InventoryPermissions.ProductionWrite)]
    public async Task<IActionResult> VersionRecipe(Guid id, SaveProductionRecipeRequest request, CancellationToken ct)
    {
        var result = await recipes.SaveAsync(id, request, ct);
        return result.AlreadyProcessed ? Ok(result) : CreatedAtAction(nameof(Recipe), new { id = result.Id }, result);
    }

    [HttpPatch("recipes/{id:guid}/status")]
    [RequirePermission(InventoryPermissions.ProductionWrite)]
    public async Task<IActionResult> RecipeStatus(Guid id, ProductionStatusRequest request, CancellationToken ct)
    {
        if (request.IsActive is not { } active)
        { ModelState.AddModelError(nameof(request.IsActive), "Indique el estado de la receta."); return ValidationProblem(ModelState); }
        return Ok(await recipes.StatusAsync(id, active, ct));
    }

    [HttpGet("orders")]
    [RequirePermission(InventoryPermissions.ProductionRead)]
    public Task<PagedResult<ProductionOrderSummary>> Orders([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? status = null, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, CancellationToken ct = default) =>
        orders.ListAsync(new PageRequest(page, pageSize), status, from, to, ct);

    [HttpGet("orders/{id:guid}")]
    [RequirePermission(InventoryPermissions.ProductionRead)]
    public Task<ProductionOrderResponse> Order(Guid id, CancellationToken ct) => orders.GetAsync(id, ct);

    [HttpGet("orders/{id:guid}/availability")]
    [RequirePermission(InventoryPermissions.ProductionRead)]
    public Task<ProductionOrderResponse> Availability(Guid id, CancellationToken ct) => orders.GetAsync(id, ct);

    [HttpPost("orders")]
    [RequirePermission(InventoryPermissions.ProductionWrite)]
    public async Task<IActionResult> CreateOrder(CreateProductionOrderRequest request, CancellationToken ct)
    {
        var result = await orders.CreateAsync(request, ct);
        return result.AlreadyProcessed ? Ok(result) : CreatedAtAction(nameof(Order), new { id = result.Order.Id }, result);
    }

    [HttpPost("orders/{id:guid}/complete")]
    [RequirePermission(InventoryPermissions.ProductionComplete)]
    public Task<ProductionOrderResponse> Complete(Guid id, CompleteProductionOrderRequest request, CancellationToken ct) => orders.CompleteAsync(id, request, ct);

    [HttpPost("orders/{id:guid}/cancel")]
    [RequirePermission(InventoryPermissions.ProductionCancel)]
    public Task<ProductionOrderResponse> Cancel(Guid id, CancelProductionOrderRequest request, CancellationToken ct) => orders.CancelAsync(id, request, ct);
}
