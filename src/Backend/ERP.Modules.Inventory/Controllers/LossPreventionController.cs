using ERP.Infrastructure.Web;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Inventory.Controllers;

/// <summary>Asistente anti-pérdidas: riesgos de vencimiento, mercadería quieta, fechas comerciales y ofertas.</summary>
[Tags("Inventory")]
public sealed class LossPreventionController(LossPreventionService service) : ApiControllerBase
{
    [HttpGet(ApiRoutes.V1 + "/loss-prevention")]
    [RequirePermission(InventoryPermissions.LossPreventionRead)]
    public Task<LossPreventionReport> Report(CancellationToken ct) => service.GetReportAsync(ct);

    [HttpGet(ApiRoutes.V1 + "/loss-prevention/products/{productId:guid}")]
    [RequirePermission(InventoryPermissions.LossPreventionRead)]
    public Task<ProductSalesInsight> ProductSales(Guid productId, CancellationToken ct) =>
        service.GetProductSalesAsync(productId, ct);

    [HttpGet(ApiRoutes.V1 + "/promotions")]
    [RequirePermission(InventoryPermissions.LossPreventionRead)]
    public Task<IReadOnlyList<PromotionSummary>> Promotions([FromQuery] bool activeOnly = true, CancellationToken ct = default) =>
        service.ListPromotionsAsync(activeOnly, ct);

    [HttpPost(ApiRoutes.V1 + "/promotions/preview")]
    [RequirePermission(InventoryPermissions.LossPreventionRead)]
    public Task<PromotionPreview> Preview(CreatePromotionRequest request, CancellationToken ct) =>
        service.PreviewPromotionAsync(request, ct);

    [HttpPost(ApiRoutes.V1 + "/promotions")]
    [RequirePermission(InventoryPermissions.PromotionsManage)]
    [ProducesResponseType<PromotionSummary>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreatePromotionRequest request, CancellationToken ct)
    {
        var created = await service.CreatePromotionAsync(request, ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPost(ApiRoutes.V1 + "/promotions/{id:guid}/cancel")]
    [RequirePermission(InventoryPermissions.PromotionsManage)]
    public Task<PromotionSummary> Cancel(Guid id, CancellationToken ct) => service.CancelPromotionAsync(id, ct);
}
