using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Sales.Models;

public enum ProformaStatus { Vigente = 1, Convertida = 2 }
public enum SalesOrderStatus { PendienteAprobacion = 1, Aprobado = 2, Rechazado = 3, Parcial = 4, Entregado = 5, Cerrado = 6 }

public sealed class SalesProforma : ITenantOwned
{
    private readonly List<SalesProformaLine> _lines = [];
    private SalesProforma() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid CustomerId { get; private set; }
    public string CustomerName { get; private set; } = string.Empty;
    public DateOnly CreatedOn { get; private set; }
    public DateOnly ValidUntil { get; private set; }
    public ProformaStatus Status { get; private set; }
    public Guid? ConvertedOrderId { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public decimal Subtotal { get; private set; }
    public decimal TaxTotal { get; private set; }
    public decimal Total { get; private set; }
    public IReadOnlyList<SalesProformaLine> Lines => _lines;

    public static SalesProforma Create(Guid id, Guid tenantId, Guid customerId, string customerName,
        DateOnly createdOn, DateOnly validUntil, Guid? userId, DateTimeOffset nowUtc,
        IReadOnlyCollection<SalesProformaLine> lines)
    {
        if (customerId == Guid.Empty || string.IsNullOrWhiteSpace(customerName))
            throw new DomainException("sales_proforma_customer_invalid", "Seleccione un cliente válido para la proforma.");
        if (validUntil < createdOn)
            throw new DomainException("sales_proforma_validity_invalid", "La vigencia debe terminar hoy o después.");
        if (lines.Count == 0)
            throw new DomainException("sales_proforma_lines_required", "La proforma requiere al menos una línea.");
        var proforma = new SalesProforma
        {
            Id = id,
            TenantId = tenantId,
            CustomerId = customerId,
            CustomerName = customerName,
            CreatedOn = createdOn,
            ValidUntil = validUntil,
            Status = ProformaStatus.Vigente,
            CreatedBy = userId,
            CreatedAtUtc = nowUtc,
        };
        foreach (var line in lines) proforma._lines.Add(line);
        proforma.Subtotal = lines.Sum(line => line.Subtotal);
        proforma.TaxTotal = lines.Sum(line => line.TaxAmount);
        proforma.Total = proforma.Subtotal + proforma.TaxTotal;
        return proforma;
    }

    public void Convert(Guid orderId, DateOnly today)
    {
        if (Status == ProformaStatus.Convertida) return;
        if (ValidUntil < today)
            throw new DomainException("sales_proforma_expired", "No se puede convertir una proforma vencida.");
        Status = ProformaStatus.Convertida;
        ConvertedOrderId = orderId;
    }
}

public sealed class SalesProformaLine : ITenantOwned
{
    private SalesProformaLine() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid ProformaId { get; private set; }
    public Guid ProductId { get; private set; }
    public string Sku { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public bool TracksInventory { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Discount { get; private set; }
    public decimal TaxRate { get; private set; }
    public decimal Subtotal { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal Total { get; private set; }

    public static SalesProformaLine Create(Guid id, Guid tenantId, Guid proformaId, Guid productId,
        string sku, string name, bool tracksInventory, decimal quantity, decimal unitPrice, decimal discount, decimal taxRate)
    {
        if (quantity <= 0m || decimal.Round(quantity, 4) != quantity)
        {
            throw new DomainException("sales_proforma_quantity_invalid", "La cantidad debe ser mayor que cero y admite hasta 4 decimales.");
        }
        if (unitPrice < 0m || decimal.Round(unitPrice, 4) != unitPrice || discount < 0m
            || decimal.Round(discount, 2) != discount || taxRate < 0m)
            throw new DomainException("sales_proforma_amount_invalid", "El precio, descuento o impuesto de la línea no es válido.");
        var subtotal = decimal.Round(quantity * unitPrice - discount, 2);
        if (subtotal < 0m)
            throw new DomainException("sales_proforma_discount_invalid", "El descuento no puede exceder el subtotal de la línea.");
        var tax = decimal.Round(subtotal * taxRate / 100m, 2);
        return new SalesProformaLine
        {
            Id = id,
            TenantId = tenantId,
            ProformaId = proformaId,
            ProductId = productId,
            Sku = sku,
            Name = name,
            TracksInventory = tracksInventory,
            Quantity = quantity,
            UnitPrice = unitPrice,
            Discount = discount,
            TaxRate = taxRate,
            Subtotal = subtotal,
            TaxAmount = tax,
            Total = subtotal + tax,
        };
    }
}

public sealed class SalesOrder : ITenantOwned
{
    private readonly List<SalesOrderLine> _lines = [];
    private SalesOrder() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid ProformaId { get; private set; }
    public Guid CustomerId { get; private set; }
    public string CustomerName { get; private set; } = string.Empty;
    public DateOnly OrderedOn { get; private set; }
    public SalesOrderStatus Status { get; private set; }
    public bool IsCredit { get; private set; }
    public DateOnly? DueDate { get; private set; }
    public Guid? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAtUtc { get; private set; }
    public string? ReviewDecision { get; private set; }
    public string? ReviewReason { get; private set; }
    public Guid? ClosedBy { get; private set; }
    public DateTimeOffset? ClosedAtUtc { get; private set; }
    public string? CloseReason { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public IReadOnlyList<SalesOrderLine> Lines => _lines;
    public IReadOnlyList<SalesOrderDelivery> Deliveries => _deliveries;
    public decimal Total => _lines.Sum(line => line.Total);

    public static SalesOrder Create(Guid id, Guid tenantId, SalesProforma proforma, DateOnly today,
        bool requiresApproval, bool isCredit, DateOnly? dueDate, Guid? userId, DateTimeOffset nowUtc)
    {
        if (proforma.ValidUntil < today || proforma.Status != ProformaStatus.Vigente)
            throw new DomainException("sales_proforma_not_convertible", "La proforma ya venció o fue convertida.");
        if (isCredit && (dueDate is null || dueDate < today))
            throw new DomainException("sales_order_due_date_invalid", "Un pedido a crédito requiere vencimiento desde hoy.");
        if (!isCredit && dueDate is not null)
            throw new DomainException("sales_order_cash_due_date_invalid", "Un pedido de contado no admite vencimiento.");
        var order = new SalesOrder
        {
            Id = id,
            TenantId = tenantId,
            ProformaId = proforma.Id,
            CustomerId = proforma.CustomerId,
            CustomerName = proforma.CustomerName,
            OrderedOn = today,
            Status = requiresApproval ? SalesOrderStatus.PendienteAprobacion : SalesOrderStatus.Aprobado,
            IsCredit = isCredit,
            DueDate = dueDate,
            CreatedBy = userId,
            CreatedAtUtc = nowUtc,
        };
        foreach (var line in proforma.Lines)
            order._lines.Add(SalesOrderLine.FromProforma(tenantId, order.Id, line));
        proforma.Convert(order.Id, today);
        return order;
    }

    public void Review(bool approve, string? reason, Guid? reviewerId, DateTimeOffset nowUtc)
    {
        if (Status != SalesOrderStatus.PendienteAprobacion)
            throw new DomainException("sales_order_review_state_invalid", "El pedido no está pendiente de aprobación.");
        if (!approve && string.IsNullOrWhiteSpace(reason))
            throw new DomainException("sales_order_rejection_reason_required", "Indique el motivo del rechazo.");
        Status = approve ? SalesOrderStatus.Aprobado : SalesOrderStatus.Rechazado;
        ReviewedBy = reviewerId;
        ReviewedAtUtc = nowUtc;
        ReviewDecision = approve ? "Aprobado" : "Rechazado";
        ReviewReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }

    public void AddDelivery(SalesOrderDelivery delivery)
    {
        if (Status is not (SalesOrderStatus.Aprobado or SalesOrderStatus.Parcial))
            throw new DomainException("sales_order_delivery_state_invalid", "El pedido debe estar aprobado y abierto para entregar.");
        foreach (var line in delivery.Lines)
        {
            var orderLine = _lines.SingleOrDefault(item => item.Id == line.OrderLineId)
                ?? throw new DomainException("sales_order_line_not_found", "La línea no pertenece al pedido.");
            orderLine.Deliver(line.Quantity, line.Discount);
        }
        _deliveries.Add(delivery);
        Status = _lines.All(line => line.PendingQuantity == 0m)
            ? SalesOrderStatus.Entregado : SalesOrderStatus.Parcial;
    }

    private readonly List<SalesOrderDelivery> _deliveries = [];

    public void Close(string reason, Guid? userId, DateTimeOffset nowUtc)
    {
        if (Status is not (SalesOrderStatus.Aprobado or SalesOrderStatus.Parcial))
            throw new DomainException("sales_order_close_state_invalid", "Solo se puede cerrar un pedido aprobado con saldo pendiente.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("sales_order_close_reason_required", "Indique el motivo para cancelar el saldo no entregado.");
        foreach (var line in _lines) line.CancelPending();
        Status = SalesOrderStatus.Cerrado;
        ClosedBy = userId;
        ClosedAtUtc = nowUtc;
        CloseReason = reason.Trim();
    }
}

public sealed class SalesOrderLine : ITenantOwned
{
    private SalesOrderLine() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid ProductId { get; private set; }
    public string Sku { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public bool TracksInventory { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal DeliveredQuantity { get; private set; }
    public decimal CancelledQuantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Discount { get; private set; }
    public decimal DeliveredDiscount { get; private set; }
    public decimal TaxRate { get; private set; }
    public decimal Subtotal { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal Total { get; private set; }
    public decimal PendingQuantity => Quantity - DeliveredQuantity - CancelledQuantity;
    public decimal RemainingDiscount => Discount - DeliveredDiscount;

    public static SalesOrderLine FromProforma(Guid tenantId, Guid orderId, SalesProformaLine line) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = tenantId,
        OrderId = orderId,
        ProductId = line.ProductId,
        Sku = line.Sku,
        Name = line.Name,
        TracksInventory = line.TracksInventory,
        Quantity = line.Quantity,
        UnitPrice = line.UnitPrice,
        Discount = line.Discount,
        TaxRate = line.TaxRate,
        Subtotal = line.Subtotal,
        TaxAmount = line.TaxAmount,
        Total = line.Total,
    };

    public void Deliver(decimal quantity, decimal discount)
    {
        if (quantity <= 0m || decimal.Round(quantity, 4) != quantity || quantity > PendingQuantity)
            throw new DomainException("sales_order_overdelivery", "La cantidad supera el saldo pendiente del pedido.");
        if (discount < 0m || discount > RemainingDiscount || decimal.Round(discount, 2) != discount)
            throw new DomainException("sales_order_discount_allocation_invalid", "El descuento asignado a la entrega no es válido.");
        DeliveredQuantity += quantity;
        DeliveredDiscount += discount;
    }

    public void CancelPending() => CancelledQuantity = PendingQuantity;
}

public sealed class SalesOrderDelivery : ITenantOwned
{
    private readonly List<SalesOrderDeliveryLine> _lines = [];
    private SalesOrderDelivery() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid? SaleId { get; private set; }
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string RequestHash { get; private set; } = string.Empty;
    public Guid WarehouseId { get; private set; }
    public DateOnly DeliveryDate { get; private set; }
    public DateTimeOffset ConfirmedAtUtc { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public IReadOnlyList<SalesOrderDeliveryLine> Lines => _lines;

    public static SalesOrderDelivery Create(Guid id, Guid tenantId, Guid orderId, string idempotencyKey,
        string requestHash, Guid warehouseId, DateOnly date, Guid? userId, DateTimeOffset nowUtc,
        IReadOnlyCollection<SalesOrderDeliveryLine> lines)
    {
        var delivery = new SalesOrderDelivery
        {
            Id = id,
            TenantId = tenantId,
            OrderId = orderId,
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
            WarehouseId = warehouseId,
            DeliveryDate = date,
            ConfirmedBy = userId,
            ConfirmedAtUtc = nowUtc,
        };
        delivery._lines.AddRange(lines);
        return delivery;
    }

    public void SetSale(Guid saleId) => SaleId = saleId;
}

public sealed class SalesOrderDeliveryLine : ITenantOwned
{
    private SalesOrderDeliveryLine() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid DeliveryId { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid OrderLineId { get; private set; }
    public Guid ProductId { get; private set; }
    public string Sku { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public decimal Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Discount { get; private set; }
    public decimal TaxRate { get; private set; }
    public decimal Subtotal { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal Total { get; private set; }

    public static SalesOrderDeliveryLine Create(Guid id, Guid tenantId, Guid deliveryId, Guid orderId,
        SalesOrderLine orderLine, decimal quantity, decimal discount) => new()
        {
            Id = id,
            TenantId = tenantId,
            DeliveryId = deliveryId,
            OrderId = orderId,
            OrderLineId = orderLine.Id,
            ProductId = orderLine.ProductId,
            Sku = orderLine.Sku,
            Name = orderLine.Name,
            Quantity = quantity,
            UnitPrice = orderLine.UnitPrice,
            Discount = discount,
            TaxRate = orderLine.TaxRate,
            Subtotal = decimal.Round(quantity * orderLine.UnitPrice - discount, 2),
            TaxAmount = decimal.Round((quantity * orderLine.UnitPrice - discount) * orderLine.TaxRate / 100m, 2),
            Total = decimal.Round(quantity * orderLine.UnitPrice - discount, 2)
            + decimal.Round((quantity * orderLine.UnitPrice - discount) * orderLine.TaxRate / 100m, 2),
        };
}
