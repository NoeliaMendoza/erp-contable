using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

[Route(ApiRoutes.V1 + "/accounting/cost-centers")]
[Tags("Accounting")]
public sealed class CostCentersController(CostCenterService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(AccountingPermissions.CostCentersRead)]
    public Task<PagedResult<CostCenterResponse>> List([FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize, [FromQuery] string? search = null,
        [FromQuery] bool? isActive = null, CancellationToken ct = default) =>
        service.ListAsync(new PageRequest(page, pageSize, search), isActive, ct);

    [HttpGet("{id:guid}")]
    [RequirePermission(AccountingPermissions.CostCentersRead)]
    public Task<CostCenterResponse> Get(Guid id, CancellationToken ct) => service.GetAsync(id, ct);

    [HttpPost]
    [RequirePermission(AccountingPermissions.CostCentersWrite)]
    public async Task<IActionResult> Create(SaveCostCenterRequest request, CancellationToken ct)
    {
        var result = await service.SaveAsync(null, request, ct);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [RequirePermission(AccountingPermissions.CostCentersWrite)]
    public Task<CostCenterResponse> Update(Guid id, SaveCostCenterRequest request, CancellationToken ct) => service.SaveAsync(id, request, ct);

    [HttpPatch("{id:guid}/status")]
    [RequirePermission(AccountingPermissions.CostCentersWrite)]
    public async Task<IActionResult> Status(Guid id, ChangeCostCenterStatusRequest request, CancellationToken ct)
    {
        if (request.IsActive is not { } active)
        {
            ModelState.AddModelError(nameof(request.IsActive), "Indique el estado del centro.");
            return ValidationProblem(ModelState);
        }

        return Ok(await service.SetStatusAsync(id, active, ct));
    }
}
