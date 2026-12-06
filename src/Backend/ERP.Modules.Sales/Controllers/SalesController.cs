using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Services;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Sales.Controllers;

[Route(ApiRoutes.V1 + "/sales")]
public sealed class SalesController(SaleService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(SalesPermissions.InvoicesRead)]
    public Task<PagedResult<SaleResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        [FromQuery] string? search = null,
        [FromQuery] Guid? customerId = null,
        [FromQuery] string? status = null,
        CancellationToken ct = default) =>
        service.ListAsync(new PageRequest(page, pageSize, search), ct, customerId, status);

    [HttpGet("customers/{customerId:guid}/statement")]
    [RequirePermission(SalesPermissions.ReceivablesRead)]
    public Task<CustomerStatement> CustomerStatement(Guid customerId, CancellationToken ct) =>
        service.GetCustomerStatementAsync(customerId, ct);

    /// <summary>Ventas confirmadas agrupadas por el período solicitado para Reporting.</summary>
    [HttpGet("report")]
    [RequirePermission(SalesPermissions.InvoicesRead)]
    public Task<SalesReportResponse> Report(
        [FromServices] SalesReportService reports,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        CancellationToken ct = default) =>
        reports.GetAsync(from, to, new PageRequest(page, pageSize), ct);

    [HttpPost("confirm")]
    [RequirePermission(SalesPermissions.InvoicesIssue)]
    public Task<SaleResponse> Confirm(ConfirmSaleRequest request, CancellationToken ct) =>
        service.ConfirmAsync(request, ct);

    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(SalesPermissions.InvoicesIssue)]
    public Task<SaleCancellationResponse> Cancel(Guid id, CancelSaleRequest request, CancellationToken ct) =>
        service.CancelAsync(id, request, ct);

    [HttpPost("{id:guid}/returns")]
    [RequirePermission(SalesPermissions.InvoicesIssue)]
    public Task<SaleReturnResponse> Return(Guid id, ReturnSaleRequest request, CancellationToken ct) =>
        service.ReturnAsync(id, request, ct);

    [HttpGet("{id:guid}")]
    [RequirePermission(SalesPermissions.InvoicesRead)]
    public Task<SaleResponse> Get(Guid id, CancellationToken ct) => service.GetAsync(id, ct);

    [HttpGet("{id:guid}/received-withholdings")]
    [RequirePermission(SalesPermissions.InvoicesRead)]
    public Task<IReadOnlyList<SaleReceivedWithholdingResponse>> ReceivedWithholdings(Guid id, CancellationToken ct) =>
        service.ListReceivedWithholdingsAsync(id, ct);

    [HttpPost("{id:guid}/received-withholdings")]
    [RequirePermission(SalesPermissions.InvoicesIssue)]
    public Task<SaleReceivedWithholdingResponse> RegisterReceivedWithholding(Guid id, RegisterReceivedWithholdingRequest request, CancellationToken ct) =>
        service.RegisterReceivedWithholdingAsync(id, request, ct);

    [HttpPost("{id:guid}/collections")]
    [RequirePermission(SalesPermissions.ReceivablesCollect)]
    public Task<SaleCollectionResponse> Collect(Guid id, RegisterSaleCollectionRequest request, CancellationToken ct) =>
        service.RegisterCollectionAsync(id, request, ct);
}
