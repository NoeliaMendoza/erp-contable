using System.Security.Cryptography;
using System.Text;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using ERP.Tributario.Tax;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ERP.Modules.Sales.Services;

public sealed class SalesOrderOptions
{
    public const string SectionName = "Sales:Orders";
    public decimal ApprovalLimit { get; set; } = 500m;
}

public sealed class SalesOrderFlowService(
    SalesDbContext db,
    IProductCatalog products,
    ITaxRateCatalogProvider taxRates,
    SaleService saleService,
    ITenantContext tenant,
    TimeProvider clock,
    SharedTenantTransactionContext sharedTransaction,
    IOptions<SalesOrderOptions> options)
{
    private readonly decimal _approvalLimit = options.Value.ApprovalLimit >= 0m
        ? options.Value.ApprovalLimit
        : throw new InvalidOperationException("Sales:Orders:ApprovalLimit no puede ser negativo.");

    public Task<ProformaResponse> CreateProformaAsync(CreateProformaRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(sharedTransaction, async token =>
        {
            var tenantId = tenant.RequireTenantId();
            var today = Today();
            if (request.ValidUntil < today)
                throw new DomainException("sales_proforma_validity_invalid", "La vigencia debe terminar hoy o después.");
            if (request.Lines.Count == 0)
                throw new DomainException("sales_proforma_lines_required", "La proforma requiere al menos una línea.");

            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.CustomerId, token)
                ?? throw new NotFoundException("Cliente", request.CustomerId);
            if (!customer.IsActive)
                throw new DomainException("sales_proforma_customer_inactive", "No se puede cotizar a un cliente inactivo.");

            var productIds = request.Lines.Select(line => line.ProductId).Distinct().ToArray();
            var catalog = (await products.GetByIdsAsync(productIds, token)).ToDictionary(item => item.ProductId);
            if (catalog.Count != productIds.Length)
                throw new DomainException("sales_proforma_product_unavailable", "Uno o más artículos no existen o no están activos en esta empresa.");

            var proformaId = Guid.CreateVersion7();
            var taxCatalog = await taxRates.GetCatalogAsync(token);
            var lines = new List<SalesProformaLine>(request.Lines.Count);
            foreach (var requestedLine in request.Lines)
            {
                var product = catalog[requestedLine.ProductId];
                if (!product.IsActive)
                    throw new DomainException("sales_proforma_product_inactive", $"El artículo '{product.Name}' está inactivo.");
                var taxCode = product.VatTreatment == VatTreatment.Standard ? "IVA-GENERAL" : "IVA-0";
                var percentage = taxCatalog.Resolve(TaxKind.Iva, taxCode, today).Percentage;
                lines.Add(SalesProformaLine.Create(Guid.CreateVersion7(), tenantId, proformaId,
                    product.ProductId, product.Code, product.Name, product.TracksInventory,
                    requestedLine.Quantity, product.Price, requestedLine.Discount, percentage));
            }

            var proforma = SalesProforma.Create(proformaId, tenantId, customer.Id, customer.Name,
                today, request.ValidUntil, tenant.UserId, clock.GetUtcNow(), lines);
            db.Proformas.Add(proforma);
            await db.SaveChangesAsync(token);
            return MapProforma(proforma, today);
        }, ct);

    public Task<PagedResult<ProformaListItem>> ListProformasAsync(PageRequest page, CancellationToken ct) =>
        db.InTenantTransactionAsync(sharedTransaction, async token =>
        {
            var today = Today();
            var query = db.Proformas.AsNoTracking();
            var total = await query.CountAsync(token);
            var items = await query.OrderByDescending(item => item.CreatedAtUtc)
                .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(token);
            return new PagedResult<ProformaListItem>(items.Select(item => new ProformaListItem(
                item.Id, item.CustomerName, item.CreatedOn, item.ValidUntil,
                ProformaStatusLabel(item, today), item.Total, item.ConvertedOrderId)).ToList(),
                total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<ProformaResponse> GetProformaAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(sharedTransaction, async token =>
        {
            var item = await db.Proformas.Include(proforma => proforma.Lines).AsNoTracking()
                .SingleOrDefaultAsync(proforma => proforma.Id == id, token)
                ?? throw new NotFoundException("Proforma", id);
            return MapProforma(item, Today());
        }, ct);

    public Task<SalesOrderResponse> ConvertProformaAsync(Guid proformaId, ConvertProformaRequest request,
        CancellationToken ct) => db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            var tenantId = tenant.RequireTenantId();
            var proforma = await db.Proformas.FromSqlInterpolated($"""
                SELECT * FROM sales.proformas WHERE tenant_id = {tenantId} AND id = {proformaId} FOR UPDATE
                """).SingleOrDefaultAsync(token) ?? throw new NotFoundException("Proforma", proformaId);
            await db.Entry(proforma).Collection(item => item.Lines).LoadAsync(token);

            var existing = await db.Orders.Include(order => order.Lines)
                .SingleOrDefaultAsync(order => order.ProformaId == proformaId, token);
            if (existing is not null)
                return await MapOrderAsync(existing, token);

            var order = SalesOrder.Create(Guid.CreateVersion7(), tenantId, proforma, Today(),
                proforma.Total > _approvalLimit, request.IsCredit, request.DueDate,
                tenant.UserId, clock.GetUtcNow());
            db.Orders.Add(order);
            await db.SaveChangesAsync(token);
            return await MapOrderAsync(order, token);
        }, ct);

    public Task<PagedResult<SalesOrderListItem>> ListOrdersAsync(PageRequest page, CancellationToken ct) =>
        db.InTenantTransactionAsync(sharedTransaction, async token =>
        {
            var query = db.Orders.AsNoTracking().Include(order => order.Lines);
            var total = await query.CountAsync(token);
            var orders = await query.OrderByDescending(order => order.CreatedAtUtc)
                .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(token);
            var items = orders.Select(order => new SalesOrderListItem(order.Id, order.ProformaId,
                order.CustomerName, order.OrderedOn, order.Status.ToString(), order.Total,
                order.Lines.Sum(line => line.PendingQuantity), order.IsCredit, order.DueDate)).ToList();
            return new PagedResult<SalesOrderListItem>(items, total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<SalesOrderResponse> GetOrderAsync(Guid orderId, CancellationToken ct) =>
        db.InTenantTransactionAsync(sharedTransaction, async token =>
        {
            var order = await LoadOrderAsync(orderId, token) ?? throw new NotFoundException("Pedido", orderId);
            return await MapOrderAsync(order, token);
        }, ct);

    public Task<SalesOrderResponse> ReviewOrderAsync(Guid orderId, bool approve, string? reason,
        CancellationToken ct) => db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            var order = await LockOrderAsync(orderId, token);
            order.Review(approve, reason, tenant.UserId, clock.GetUtcNow());
            await db.SaveChangesAsync(token);
            return await MapOrderAsync(order, token);
        }, ct);

    public Task<SalesOrderDeliveryResponse> ConfirmDeliveryAsync(Guid orderId,
        ConfirmSalesOrderDeliveryRequest request, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            var tenantId = tenant.RequireTenantId();
            var idempotencyKey = request.IdempotencyKey?.Trim();
            if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100
                || request.WarehouseId == Guid.Empty || request.DeliveryDate == default || request.Lines.Count == 0)
                throw new DomainException("sales_delivery_request_invalid", "Complete clave, bodega, fecha y líneas de entrega.");
            if (request.Lines.Select(line => line.OrderLineId).Distinct().Count() != request.Lines.Count)
                throw new DomainException("sales_delivery_duplicate_lines", "Cada línea del pedido puede aparecer una sola vez por entrega.");

            var order = await LockOrderAsync(orderId, token);
            await db.Entry(order).Collection(item => item.Lines).LoadAsync(token);
            var hash = RequestHash(request);
            var prior = await db.Deliveries.Include(delivery => delivery.Lines)
                .SingleOrDefaultAsync(delivery => delivery.IdempotencyKey == idempotencyKey, token);
            if (prior is not null)
            {
                if (prior.OrderId != orderId || prior.RequestHash != hash)
                    throw new ConflictException("sales_delivery_idempotency_conflict", "La clave de reintento ya se usó con otra entrega.");
                return await MapDeliveryAsync(prior, token);
            }

            if (order.Status is not (SalesOrderStatus.Aprobado or SalesOrderStatus.Parcial))
                throw new DomainException("sales_order_not_deliverable", "El pedido debe estar aprobado y abierto para entregar.");
            var lineMap = order.Lines.ToDictionary(line => line.Id);
            var deliveryId = Guid.CreateVersion7();
            var deliveryLines = new List<SalesOrderDeliveryLine>(request.Lines.Count);
            var saleLines = new List<SaleLineRequest>(request.Lines.Count);
            var prices = new List<SaleService.OrderPriceSnapshot>(request.Lines.Count);
            foreach (var requestedLine in request.Lines.OrderBy(line => line.OrderLineId))
            {
                if (!lineMap.TryGetValue(requestedLine.OrderLineId, out var orderLine))
                    throw new DomainException("sales_order_line_not_found", "La línea no pertenece al pedido.");
                var discount = requestedLine.Quantity == orderLine.PendingQuantity
                    ? orderLine.RemainingDiscount
                    : decimal.Round(orderLine.Discount * requestedLine.Quantity / orderLine.Quantity, 2);
                var line = SalesOrderDeliveryLine.Create(Guid.CreateVersion7(), tenantId, deliveryId,
                    order.Id, orderLine, requestedLine.Quantity, discount);
                deliveryLines.Add(line);
                saleLines.Add(new SaleLineRequest(orderLine.ProductId, requestedLine.Quantity, discount));
                prices.Add(new SaleService.OrderPriceSnapshot(orderLine.UnitPrice, orderLine.TaxRate,
                    orderLine.Sku, orderLine.Name));
            }

            var delivery = SalesOrderDelivery.Create(deliveryId, tenantId, order.Id, idempotencyKey,
                hash, request.WarehouseId, request.DeliveryDate, tenant.UserId, clock.GetUtcNow(), deliveryLines);
            order.AddDelivery(delivery);
            db.Deliveries.Add(delivery);
            await db.SaveChangesAsync(token);

            var sale = await saleService.ConfirmFromOrderAsync(new ConfirmSaleRequest(order.CustomerId,
                request.DeliveryDate, $"sales:delivery:{delivery.Id:D}", request.WarehouseId, saleLines,
                SimulateElectronicInvoice: false, IsCredit: order.IsCredit, DueDate: order.DueDate), prices, token);
            delivery.SetSale(sale.Id);
            await db.SaveChangesAsync(token);
            return await MapDeliveryAsync(delivery, token, sale);
        }, ct);

    public Task<SalesOrderResponse> CloseOrderAsync(Guid orderId, CloseSalesOrderRequest request,
        CancellationToken ct) => db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            var order = await LockOrderAsync(orderId, token);
            await db.Entry(order).Collection(item => item.Lines).LoadAsync(token);
            order.Close(request.Reason, tenant.UserId, clock.GetUtcNow());
            await db.SaveChangesAsync(token);
            return await MapOrderAsync(order, token);
        }, ct);

    private async Task<SalesOrder?> LoadOrderAsync(Guid orderId, CancellationToken ct) =>
        await db.Orders.AsSplitQuery().Include(order => order.Lines).Include(order => order.Deliveries)
            .ThenInclude(delivery => delivery.Lines).SingleOrDefaultAsync(order => order.Id == orderId, ct);

    private async Task<SalesOrder> LockOrderAsync(Guid orderId, CancellationToken ct)
    {
        var tenantId = tenant.RequireTenantId();
        return await db.Orders.FromSqlInterpolated($"""
            SELECT * FROM sales.orders WHERE tenant_id = {tenantId} AND id = {orderId} FOR UPDATE
            """).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Pedido", orderId);
    }

    private async Task<SalesOrderResponse> MapOrderAsync(SalesOrder order, CancellationToken ct)
    {
        if (order.Lines.Count == 0)
        {
            await db.Entry(order).Collection(item => item.Lines).LoadAsync(ct);
        }
        if (order.Deliveries.Count == 0)
        {
            await db.Entry(order).Collection(item => item.Deliveries).Query()
                .Include(delivery => delivery.Lines).LoadAsync(ct);
        }
        var deliveryResponses = new List<SalesOrderDeliveryResponse>(order.Deliveries.Count);
        foreach (var delivery in order.Deliveries)
            deliveryResponses.Add(await MapDeliveryAsync(delivery, ct));
        return new SalesOrderResponse(order.Id, order.ProformaId, order.CustomerId, order.CustomerName,
            order.OrderedOn, order.Status.ToString(), order.IsCredit, order.DueDate, order.Total,
            order.ReviewedBy, order.ReviewedAtUtc, order.ReviewDecision, order.ReviewReason,
            order.ClosedBy, order.ClosedAtUtc, order.CloseReason,
            order.Lines.Select(line => new SalesOrderLineResponse(line.Id, line.ProductId, line.Sku,
                line.Name, line.TracksInventory, line.Quantity, line.DeliveredQuantity,
                line.CancelledQuantity, line.PendingQuantity, line.UnitPrice, line.Discount,
                line.TaxRate, line.Total)).ToList(), deliveryResponses);
    }

    private async Task<SalesOrderDeliveryResponse> MapDeliveryAsync(SalesOrderDelivery delivery,
        CancellationToken ct, SaleResponse? sale = null)
    {
        if (delivery.Lines.Count == 0)
            await db.Entry(delivery).Collection(item => item.Lines).LoadAsync(ct);
        sale ??= await db.Sales.AsNoTracking().Where(item => item.Id == delivery.SaleId)
            .Select(item => new SaleResponse(item.Id, item.Number, item.CustomerName, item.CustomerId,
                item.SaleDate, item.Status.ToString(), item.Subtotal, item.TaxTotal, item.Total,
                item.ElectronicStatus, item.StockMovementId, item.JournalEntryId, item.InvoiceSequential,
                item.AccessKey, item.EstablishmentCode, item.EmissionPointCode,
                Array.Empty<SaleLineResponse>(), item.IsCredit, item.DueDate))
            .SingleOrDefaultAsync(ct) ?? throw new DomainException("sales_delivery_sale_missing", "No se encontró la venta de la entrega.");
        return new SalesOrderDeliveryResponse(delivery.Id, delivery.IdempotencyKey,
            delivery.WarehouseId, delivery.DeliveryDate, delivery.ConfirmedAtUtc, delivery.ConfirmedBy,
            sale.Id, sale.StockMovementId, sale.JournalEntryId, delivery.Lines.Sum(line => line.Total),
            delivery.Lines.Select(line => new SalesOrderDeliveryLineResponse(line.OrderLineId,
                line.ProductId, line.Sku, line.Name, line.Quantity, line.UnitPrice, line.Discount,
                line.TaxRate, line.Subtotal, line.TaxAmount, line.Total)).ToList());
    }

    private static ProformaResponse MapProforma(SalesProforma proforma, DateOnly today) => new(
        proforma.Id, proforma.CustomerId, proforma.CustomerName, proforma.CreatedOn, proforma.ValidUntil,
        ProformaStatusLabel(proforma, today), proforma.ConvertedOrderId, proforma.Subtotal,
        proforma.TaxTotal, proforma.Total, proforma.Lines.Select(line => new ProformaLineResponse(
            line.Id, line.ProductId, line.Sku, line.Name, line.Quantity, line.UnitPrice,
            line.Discount, line.TaxRate, line.Subtotal, line.TaxAmount, line.Total)).ToList());

    private static string ProformaStatusLabel(SalesProforma proforma, DateOnly today) =>
        proforma.Status == ProformaStatus.Vigente && proforma.ValidUntil < today
            ? "Vencida" : proforma.Status.ToString();

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private static string RequestHash(ConfirmSalesOrderDeliveryRequest request)
    {
        var lines = string.Join(';', request.Lines.OrderBy(line => line.OrderLineId)
            .Select(line => $"{line.OrderLineId:D}:{line.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
        var payload = $"{request.WarehouseId:D}|{request.DeliveryDate:yyyy-MM-dd}|{lines}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }
}
