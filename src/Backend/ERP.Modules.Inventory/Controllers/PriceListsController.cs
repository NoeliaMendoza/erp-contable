using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Services;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Inventory.Controllers;

/// <summary>Listas de precios comerciales con vigencia y escalas por cantidad (INV-07).</summary>
[Route(ApiRoutes.V1 + "/price-lists")]
[Tags("Inventory")]
public sealed class PriceListsController(PriceListService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(InventoryPermissions.PriceListsRead)]
    public Task<PagedResult<PriceListResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        [FromQuery] string? search = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] DateOnly? activeOn = null,
        CancellationToken ct = default) =>
        service.ListAsync(new PageRequest(page, pageSize, search), isActive, activeOn, ct);

    [HttpGet("suggested-price")]
    [RequirePermission(InventoryPermissions.PriceListsRead)]
    public Task<SuggestedPriceResponse> GetSuggestedPrice(
        [FromQuery] Guid productId,
        [FromQuery] decimal quantity = 1m,
        [FromQuery] Guid? priceListId = null,
        [FromQuery] DateOnly? date = null,
        CancellationToken ct = default) =>
        service.GetSuggestedPriceDtoAsync(productId, quantity, priceListId, date, ct);

    [HttpGet("{id:guid}")]
    [RequirePermission(InventoryPermissions.PriceListsRead)]
    public Task<PriceListResponse> Get(Guid id, CancellationToken ct) =>
        service.GetAsync(id, ct);

    [HttpPost]
    [RequirePermission(InventoryPermissions.PriceListsWrite)]
    [ProducesResponseType<PriceListResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        SavePriceListRequest request,
        [FromServices] IValidator<SavePriceListRequest> validator,
        CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        var created = await service.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [RequirePermission(InventoryPermissions.PriceListsWrite)]
    public async Task<IActionResult> Update(
        Guid id,
        SavePriceListRequest request,
        [FromServices] IValidator<SavePriceListRequest> validator,
        CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, request, ct) is { } invalid)
        {
            return invalid;
        }

        return Ok(await service.UpdateAsync(id, request, ct));
    }

    [HttpPatch("{id:guid}/status")]
    [RequirePermission(InventoryPermissions.PriceListsWrite)]
    public Task<PriceListResponse> ChangeStatus(Guid id, ChangeStatusRequest request, CancellationToken ct) =>
        service.SetStatusAsync(id, request.IsActive, ct);
}
