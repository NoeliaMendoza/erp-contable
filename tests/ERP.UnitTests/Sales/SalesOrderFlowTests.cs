using ERP.BuildingBlocks.Domain;
using ERP.Modules.Sales.Models;

namespace ERP.UnitTests.Sales;

public sealed class SalesOrderFlowTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();

    [Fact]
    public void Proforma_guarda_totales_y_rechaza_vigencia_anterior()
    {
        var line = CreateProformaLine();
        var proforma = SalesProforma.Create(Guid.NewGuid(), TenantId, CustomerId, "Cliente",
            Today, Today.AddDays(3), Guid.NewGuid(), DateTimeOffset.UtcNow, [line]);

        Assert.Equal(60m, proforma.Subtotal);
        Assert.Equal(0m, proforma.TaxTotal);
        Assert.Equal(60m, proforma.Total);
        var exception = Assert.Throws<DomainException>(() => SalesProforma.Create(Guid.NewGuid(), TenantId,
            CustomerId, "Cliente", Today, Today.AddDays(-1), null, DateTimeOffset.UtcNow, [line]));
        Assert.Equal("sales_proforma_validity_invalid", exception.Code);
    }

    [Fact]
    public void Proforma_vigente_se_convierte_una_vez_y_pedido_registra_aprobacion_o_rechazo()
    {
        var proforma = CreateProforma();
        var order = SalesOrder.Create(Guid.NewGuid(), TenantId, proforma, Today,
            requiresApproval: true, isCredit: false, dueDate: null, Guid.NewGuid(), DateTimeOffset.UtcNow);

        Assert.Equal(SalesOrderStatus.PendienteAprobacion, order.Status);
        Assert.Equal(ProformaStatus.Convertida, proforma.Status);
        order.Review(false, "Falta autorización", Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Equal(SalesOrderStatus.Rechazado, order.Status);
        Assert.Equal("Rechazado", order.ReviewDecision);
        Assert.NotNull(order.ReviewedBy);
        Assert.NotNull(order.ReviewedAtUtc);
        Assert.Equal("Falta autorización", order.ReviewReason);
    }

    [Fact]
    public void Pedido_aprobado_acepta_entregas_parciales_y_cierra_saldo_con_motivo()
    {
        var order = CreateApprovedOrder();
        var orderLine = Assert.Single(order.Lines);
        var firstDelivery = CreateDelivery(order.Id, orderLine, 2m, "delivery-1");
        order.AddDelivery(firstDelivery);

        Assert.Equal(SalesOrderStatus.Parcial, order.Status);
        Assert.Equal(2m, orderLine.DeliveredQuantity);
        Assert.Equal(4m, orderLine.PendingQuantity);

        order.Close("Cliente canceló el saldo", Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Equal(SalesOrderStatus.Cerrado, order.Status);
        Assert.Equal(4m, orderLine.CancelledQuantity);
        Assert.Equal(0m, orderLine.PendingQuantity);
        Assert.Equal("Cliente canceló el saldo", order.CloseReason);
    }

    [Fact]
    public void Entrega_rechaza_sobreentrega_y_pedido_aun_no_aprobado()
    {
        var order = CreateApprovedOrder();
        var orderLine = Assert.Single(order.Lines);
        var exception = Assert.Throws<DomainException>(() => orderLine.Deliver(7m, 0m));
        Assert.Equal("sales_order_overdelivery", exception.Code);

        var pendingOrder = SalesOrder.Create(Guid.NewGuid(), TenantId, CreateProforma(), Today,
            requiresApproval: true, isCredit: false, dueDate: null, null, DateTimeOffset.UtcNow);
        var delivery = CreateDelivery(pendingOrder.Id, Assert.Single(pendingOrder.Lines), 1m, "delivery-pending");
        var stateException = Assert.Throws<DomainException>(() => pendingOrder.AddDelivery(delivery));
        Assert.Equal("sales_order_delivery_state_invalid", stateException.Code);
    }

    [Fact]
    public void Rechazo_y_pedido_credito_validan_motivo_y_vencimiento()
    {
        var order = SalesOrder.Create(Guid.NewGuid(), TenantId, CreateProforma(), Today,
            requiresApproval: true, isCredit: false, dueDate: null, null, DateTimeOffset.UtcNow);
        var missingReason = Assert.Throws<DomainException>(() => order.Review(false, " ", null, DateTimeOffset.UtcNow));
        Assert.Equal("sales_order_rejection_reason_required", missingReason.Code);
        var badDueDate = Assert.Throws<DomainException>(() => SalesOrder.Create(Guid.NewGuid(), TenantId,
            CreateProforma(), Today, false, isCredit: true, dueDate: Today.AddDays(-1), null, DateTimeOffset.UtcNow));
        Assert.Equal("sales_order_due_date_invalid", badDueDate.Code);
    }

    private static SalesProforma CreateProforma()
    {
        var id = Guid.NewGuid();
        return SalesProforma.Create(id, TenantId, CustomerId, "Cliente", Today,
            Today.AddDays(5), Guid.NewGuid(), DateTimeOffset.UtcNow,
            [CreateProformaLine(id)]);
    }

    private static SalesProformaLine CreateProformaLine(Guid? proformaId = null) => SalesProformaLine.Create(Guid.NewGuid(),
        TenantId, proformaId ?? Guid.NewGuid(), Guid.NewGuid(), "SKU-01", "Producto", true, 6m, 10m, 0m, 0m);

    private static SalesOrder CreateApprovedOrder()
    {
        var proforma = CreateProforma();
        var order = SalesOrder.Create(Guid.NewGuid(), TenantId, proforma, Today,
            requiresApproval: false, isCredit: false, dueDate: null, Guid.NewGuid(), DateTimeOffset.UtcNow);
        return order;
    }

    private static SalesOrderDelivery CreateDelivery(Guid orderId, SalesOrderLine line, decimal quantity,
        string key)
    {
        var deliveryId = Guid.NewGuid();
        return SalesOrderDelivery.Create(deliveryId, TenantId, orderId, key, "hash", Guid.NewGuid(), Today,
            Guid.NewGuid(), DateTimeOffset.UtcNow,
            [SalesOrderDeliveryLine.Create(Guid.NewGuid(), TenantId, deliveryId, orderId, line, quantity, 0m)]);
    }
}
