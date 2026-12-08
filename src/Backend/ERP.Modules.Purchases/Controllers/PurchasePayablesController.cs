using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Purchases.Controllers;

[Route(ApiRoutes.V1 + "/purchase-payables")]
[Tags("Purchases")]
public sealed class PurchasePayablesController(PurchasePayablesService service) : ApiControllerBase
{
    [HttpGet("documents")]
    [RequirePermission(PurchasesPermissions.DocumentsRead)]
    public Task<PagedResult<PayableDocumentResponse>> Pending(
        [FromQuery] Guid? supplierId = null, [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize, CancellationToken ct = default) =>
        service.ListPendingAsync(new PageRequest(page, pageSize), supplierId, ct);

    [HttpGet("suppliers")]
    [RequirePermission(PurchasesPermissions.DocumentsRead)]
    public Task<PagedResult<SupplierBalanceResponse>> Balances(
        [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        [FromQuery] bool includeSettled = false, CancellationToken ct = default) =>
        service.ListBalancesAsync(new PageRequest(page, pageSize), includeSettled, ct);

    [HttpGet("suppliers/{supplierId:guid}/statement")]
    [RequirePermission(PurchasesPermissions.DocumentsRead)]
    public Task<SupplierStatementResponse> Statement(Guid supplierId, [FromQuery] DateOnly? asOf = null,
        [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize, CancellationToken ct = default) =>
        service.GetStatementAsync(supplierId, asOf, new PageRequest(page, pageSize), ct);

    [HttpPost("documents/{id:guid}/payments")]
    [RequirePermission(PurchasesPermissions.PaymentsRegister)]
    public Task<PurchasePaymentResponse> Pay(Guid id, RegisterPurchasePaymentRequest request, CancellationToken ct) =>
        service.RegisterAsync(id, request, ct);
}
