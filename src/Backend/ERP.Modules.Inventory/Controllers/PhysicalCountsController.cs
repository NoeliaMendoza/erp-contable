using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Inventory.Controllers;

/// <summary>Toma física de inventario por bodega con revisión previa y ajuste contable vinculado (INV-05).</summary>
[Tags("Inventory")]
public sealed class PhysicalCountsController(PhysicalCountService counts) : ApiControllerBase
{
    private const string Route = ApiRoutes.V1 + "/stock/physical-counts";

    [HttpGet(Route)]
    [RequirePermission(InventoryPermissions.KardexRead)]
    public Task<PagedResult<PhysicalCountResponse>> List(
        [FromQuery] Guid? warehouseId = null,
        [FromQuery] Guid? productId = null,
        [FromQuery] bool? pending = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        CancellationToken ct = default) =>
        counts.ListAsync(warehouseId, productId, pending, new PageRequest(page, pageSize), ct);

    [HttpGet(Route + "/{id:guid}")]
    [RequirePermission(InventoryPermissions.KardexRead)]
    public Task<PhysicalCountResponse> Get(Guid id, CancellationToken ct) =>
        counts.GetAsync(id, ct);

    [HttpPost(Route)]
    [RequirePermission(InventoryPermissions.MovementsRegister)]
    public Task<PhysicalCountResponse> Register(RegisterPhysicalCountRequest request, CancellationToken ct) =>
        counts.RegisterAsync(request, ct);

    [HttpPost(Route + "/{id:guid}/apply")]
    [RequirePermission(InventoryPermissions.MovementsRegister)]
    public Task<PhysicalCountResponse> Apply(Guid id, [FromBody] ApplyPhysicalCountRequest? request = null, CancellationToken ct = default) =>
        counts.ApplyAsync(id, request ?? new ApplyPhysicalCountRequest(null, null, null), ct);
}
