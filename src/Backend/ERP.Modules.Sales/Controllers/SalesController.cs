using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Services;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Sales.Controllers;

[Route(ApiRoutes.V1 + "/sales")]
public sealed class SalesController(SaleService service) : ApiControllerBase
{
    [HttpPost("proformas")]
    [RequirePermission(SalesPermissions.ProformasWrite)]
    public Task<ProformaResponse> CreateProforma([FromServices] SalesOrderFlowService flow,
        CreateProformaRequest request, CancellationToken ct) => flow.CreateProformaAsync(request, ct);

    [HttpGet("proformas")]
    [RequirePermission(SalesPermissions.ProformasRead)]
    public Task<PagedResult<ProformaListItem>> ListProformas([FromServices] SalesOrderFlowService flow,
        [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        CancellationToken ct = default) => flow.ListProformasAsync(new PageRequest(page, pageSize), ct);

    [HttpGet("proformas/{id:guid}")]
    [RequirePermission(SalesPermissions.ProformasRead)]
    public Task<ProformaResponse> GetProforma(Guid id, [FromServices] SalesOrderFlowService flow,
        CancellationToken ct) => flow.GetProformaAsync(id, ct);

    [HttpPost("proformas/{id:guid}/convert")]
    [RequirePermission(SalesPermissions.OrdersWrite)]
    public Task<SalesOrderResponse> ConvertProforma(Guid id, ConvertProformaRequest request,
        [FromServices] SalesOrderFlowService flow, CancellationToken ct) =>
        flow.ConvertProformaAsync(id, request, ct);

    [HttpGet("orders")]
    [RequirePermission(SalesPermissions.OrdersRead)]
    public Task<PagedResult<SalesOrderListItem>> ListOrders([FromServices] SalesOrderFlowService flow,
        [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        CancellationToken ct = default) => flow.ListOrdersAsync(new PageRequest(page, pageSize), ct);

    [HttpGet("orders/{id:guid}")]
    [RequirePermission(SalesPermissions.OrdersRead)]
    public Task<SalesOrderResponse> GetOrder(Guid id, [FromServices] SalesOrderFlowService flow,
        CancellationToken ct) => flow.GetOrderAsync(id, ct);

    [HttpPost("orders/{id:guid}/approve")]
    [RequirePermission(SalesPermissions.OrdersApprove)]
    public Task<SalesOrderResponse> ApproveOrder(Guid id, ReviewSalesOrderRequest request,
        [FromServices] SalesOrderFlowService flow, CancellationToken ct) =>
        flow.ReviewOrderAsync(id, true, request.Reason, ct);

    [HttpPost("orders/{id:guid}/reject")]
    [RequirePermission(SalesPermissions.OrdersApprove)]
    public Task<SalesOrderResponse> RejectOrder(Guid id, ReviewSalesOrderRequest request,
        [FromServices] SalesOrderFlowService flow, CancellationToken ct) =>
        flow.ReviewOrderAsync(id, false, request.Reason, ct);

    [HttpPost("orders/{id:guid}/deliveries")]
    [RequirePermission(SalesPermissions.OrdersDeliver)]
    public Task<SalesOrderDeliveryResponse> ConfirmDelivery(Guid id,
        ConfirmSalesOrderDeliveryRequest request, [FromServices] SalesOrderFlowService flow,
        CancellationToken ct) => flow.ConfirmDeliveryAsync(id, request, ct);

    [HttpPost("orders/{id:guid}/close")]
    [RequirePermission(SalesPermissions.OrdersClose)]
    public Task<SalesOrderResponse> CloseOrder(Guid id, CloseSalesOrderRequest request,
        [FromServices] SalesOrderFlowService flow, CancellationToken ct) =>
        flow.CloseOrderAsync(id, request, ct);

    [HttpGet]
    [RequirePermission(SalesPermissions.InvoicesRead)]
    public Task<PagedResult<SaleResponse>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        [FromQuery] string? search = null,
        [FromQuery] Guid? customerId = null,
        [FromQuery] string? status = null,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        CancellationToken ct = default) =>
        service.ListAsync(new PageRequest(page, pageSize, search), ct, customerId, status, from, to);

    [HttpGet("overdue")]
    [RequirePermission(SalesPermissions.InvoicesRead)]
    [RequirePermission(SalesPermissions.ReceivablesRead)]
    public Task<PagedResult<SaleResponse>> Overdue(
        [FromQuery] int page = 1, [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        [FromQuery] string? search = null, [FromQuery] Guid? customerId = null, CancellationToken ct = default) =>
        service.ListAsync(new PageRequest(page, pageSize, search), ct, customerId, overdueOnly: true);

    [HttpGet("simulated-invoices")]
    [RequirePermission(SalesPermissions.InvoicesRead)]
    public Task<PagedResult<SimulatedInvoiceSummary>> ListSimulatedInvoices(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        CancellationToken ct = default) =>
        service.ListSimulatedInvoicesAsync(new PageRequest(page, pageSize), ct);

    [HttpGet("{id:guid}/simulated-invoice")]
    [RequirePermission(SalesPermissions.InvoicesRead)]
    public Task<SimulatedInvoiceDetail> GetSimulatedInvoice(Guid id, CancellationToken ct) =>
        service.GetSimulatedInvoiceAsync(id, ct);

    [HttpGet("customers/{customerId:guid}/statement")]
    [RequirePermission(SalesPermissions.ReceivablesRead)]
    public Task<CustomerStatement> CustomerStatement(Guid customerId, CancellationToken ct) =>
        service.GetCustomerStatementAsync(customerId, ct);

    [HttpGet("suggested-price")]
    [RequirePermission(SalesPermissions.InvoicesIssue)]
    public Task<SuggestedSalePriceResponse> SuggestedPrice(
        [FromQuery] Guid customerId,
        [FromQuery] Guid productId,
        [FromQuery] decimal quantity = 1m,
        [FromQuery] DateOnly? date = null,
        CancellationToken ct = default) =>
        service.GetSuggestedPriceAsync(customerId, productId, quantity, date, ct);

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
