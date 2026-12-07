using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

[Route(ApiRoutes.V1 + "/accounting/fixed-assets")]
[Tags("Accounting")]
public sealed class FixedAssetsController(FixedAssetService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(AccountingPermissions.FixedAssetsRead)]
    public Task<IReadOnlyList<FixedAssetResponse>> List(CancellationToken ct) => service.ListAsync(ct);

    [HttpGet("{id:guid}")]
    [RequirePermission(AccountingPermissions.FixedAssetsRead)]
    public Task<FixedAssetResponse> Get(Guid id, CancellationToken ct) => service.GetAsync(id, ct);

    [HttpPost]
    [RequirePermission(AccountingPermissions.FixedAssetsWrite)]
    [ProducesResponseType<FixedAssetResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(SaveFixedAssetRequest request, CancellationToken ct)
    {
        var asset = await service.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = asset.Id }, asset);
    }

    [HttpGet("depreciation/preview")]
    [RequirePermission(AccountingPermissions.FixedAssetsRead)]
    public Task<IReadOnlyList<AssetDepreciationPreview>> Preview([FromQuery] int year, [FromQuery] int month, CancellationToken ct) =>
        service.PreviewAsync(year, month, ct);

    [HttpGet("depreciation")]
    [RequirePermission(AccountingPermissions.FixedAssetsRead)]
    public Task<IReadOnlyList<AssetDepreciationResponse>> Depreciations([FromQuery] int year, [FromQuery] int month, CancellationToken ct) =>
        service.ListDepreciationsAsync(year, month, ct);

    [HttpPost("{assetId:guid}/depreciation/{year:int}/{month:int}")]
    [RequirePermission(AccountingPermissions.FixedAssetsPost)]
    public Task<AssetDepreciationResponse> PostDepreciation(Guid assetId, int year, int month, CancellationToken ct) =>
        service.PostDepreciationAsync(assetId, year, month, ct);

    [HttpPost("depreciation/{id:guid}/reverse")]
    [RequirePermission(AccountingPermissions.FixedAssetsReverse)]
    public Task<AssetDepreciationResponse> ReverseDepreciation(Guid id, ReverseFixedAssetOperationRequest request, CancellationToken ct) =>
        service.ReverseDepreciationAsync(id, request, ct);

    [HttpPost("{assetId:guid}/disposals")]
    [RequirePermission(AccountingPermissions.FixedAssetsWrite)]
    [ProducesResponseType<FixedAssetDisposalResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Dispose(Guid assetId, DisposeFixedAssetRequest request, CancellationToken ct)
    {
        var disposal = await service.DisposeAsync(assetId, request, ct);
        return CreatedAtAction(nameof(GetDisposal), new { id = disposal.Id }, disposal);
    }

    [HttpGet("disposals/{id:guid}")]
    [RequirePermission(AccountingPermissions.FixedAssetsRead)]
    public Task<FixedAssetDisposalResponse> GetDisposal(Guid id, CancellationToken ct) =>
        service.GetDisposalAsync(id, ct);

    [HttpPost("disposals/{id:guid}/reverse")]
    [RequirePermission(AccountingPermissions.FixedAssetsReverse)]
    public Task<FixedAssetDisposalResponse> ReverseDisposal(Guid id, ReverseFixedAssetOperationRequest request, CancellationToken ct) =>
        service.ReverseDisposalAsync(id, request, ct);

    [HttpGet("reconciliation")]
    [RequirePermission(AccountingPermissions.FixedAssetsReconcile)]
    public Task<IReadOnlyList<FixedAssetReconciliationResponse>> Reconcile(CancellationToken ct) =>
        service.ReconcileAsync(ct);
}
