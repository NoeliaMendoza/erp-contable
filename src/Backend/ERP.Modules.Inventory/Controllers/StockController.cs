using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Services;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Inventory.Controllers;

/// <summary>
/// Bodegas, ajustes, existencias y kardex de la empresa activa.
/// </summary>
[Tags("Inventory")]
public sealed class StockController(WarehouseService warehouses, StockReportService reports, StockAdjustmentService adjustments) : ApiControllerBase
{
    [HttpPost(ApiRoutes.V1 + "/stock/adjustments")]
    [RequirePermission(InventoryPermissions.MovementsRegister)]
    public Task<StockAdjustmentResponse> AdjustStock(StockAdjustmentRequest request, CancellationToken ct) =>
        adjustments.RegisterAsync(request, ct);

    [HttpGet(ApiRoutes.V1 + "/warehouses")]
    [RequirePermission(InventoryPermissions.KardexRead)]
    public Task<IReadOnlyList<WarehouseResponse>> ListWarehouses(CancellationToken ct) => warehouses.ListAsync(ct);

    [HttpPost(ApiRoutes.V1 + "/warehouses")]
    [RequirePermission(InventoryPermissions.WarehousesManage)]
    [ProducesResponseType<WarehouseResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateWarehouse(CreateWarehouseRequest request, [FromServices] IValidator<CreateWarehouseRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var created = await warehouses.CreateAsync(request, ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPut(ApiRoutes.V1 + "/warehouses/{id:guid}")]
    [RequirePermission(InventoryPermissions.WarehousesManage)]
    public async Task<IActionResult> RenameWarehouse(Guid id, RenameWarehouseRequest request, [FromServices] IValidator<RenameWarehouseRequest> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await warehouses.RenameAsync(id, request, ct));
    }

    [HttpPatch(ApiRoutes.V1 + "/warehouses/{id:guid}/status")]
    [RequirePermission(InventoryPermissions.WarehousesManage)]
    public Task<WarehouseResponse> ChangeWarehouseStatus(Guid id, ChangeStatusRequest request, CancellationToken ct) =>
        warehouses.SetStatusAsync(id, request.IsActive, ct);

    /// <summary>Existencias por bodega; sin <paramref name="warehouseId"/> usa la bodega principal.</summary>
    [HttpGet(ApiRoutes.V1 + "/stock")]
    [RequirePermission(InventoryPermissions.KardexRead)]
    public Task<StockReportResponse> Stock(
        [FromQuery] Guid? warehouseId = null, [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        [FromQuery] string? search = null, [FromQuery] bool? isActive = null, [FromQuery] bool? belowMinimum = null,
        CancellationToken ct = default) =>
        reports.GetStockAsync(warehouseId, new PageRequest(page, pageSize, search), isActive, belowMinimum, ct);

    /// <summary>Kardex del artículo; sin <paramref name="warehouseId"/> usa la bodega principal. Fechas inclusivas.</summary>
    [HttpGet(ApiRoutes.V1 + "/products/{productId:guid}/kardex")]
    [RequirePermission(InventoryPermissions.KardexRead)]
    public Task<KardexResponse> Kardex(
        Guid productId, [FromQuery] Guid? warehouseId = null, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        [FromQuery] Guid? movementId = null, CancellationToken ct = default) =>
        reports.GetKardexAsync(productId, warehouseId, from, to, new PageRequest(page, pageSize), movementId, ct);

    /// <summary>Saldos por lote de un artículo en una bodega, ordenados por FEFO.</summary>
    [HttpGet(ApiRoutes.V1 + "/products/{productId:guid}/lots")]
    [RequirePermission(InventoryPermissions.KardexRead)]
    public Task<ProductLotsResponse> Lots(
        Guid productId,
        [FromQuery] Guid? warehouseId = null,
        [FromQuery] bool onlyAvailable = false,
        [FromQuery] DateOnly? asOf = null,
        CancellationToken ct = default) =>
        reports.GetLotsAsync(productId, warehouseId, onlyAvailable, asOf, ct);

    /// <summary>Propuesta FEFO para despachar una cantidad solicitada desde lotes vigentes.</summary>
    [HttpGet(ApiRoutes.V1 + "/products/{productId:guid}/fefo")]
    [RequirePermission(InventoryPermissions.KardexRead)]
    public Task<FefoProposalResponse> ProposeFefo(
        Guid productId,
        [FromQuery] decimal quantity,
        [FromQuery] Guid? warehouseId = null,
        [FromQuery] DateOnly? date = null,
        CancellationToken ct = default) =>
        reports.ProposeFefoAsync(productId, warehouseId, quantity, date, ct);

    /// <summary>Series registradas para un artículo con su estado y bodega.</summary>
    [HttpGet(ApiRoutes.V1 + "/products/{productId:guid}/serials")]
    [RequirePermission(InventoryPermissions.KardexRead)]
    public Task<ProductSerialsResponse> Serials(
        Guid productId,
        [FromQuery] Guid? warehouseId = null,
        [FromQuery] string? status = null,
        CancellationToken ct = default) =>
        reports.GetSerialsAsync(productId, warehouseId, status, ct);
}
