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
    public void Proforma_rechaza_cliente_vacío_nombre_inválido_y_sin_líneas()
    {
        var line = CreateProformaLine();
        var invalidCustomer = Assert.Throws<DomainException>(() => SalesProforma.Create(Guid.NewGuid(), TenantId,
            Guid.Empty, "Cliente", Today, Today, null, DateTimeOffset.UtcNow, [line]));
        Assert.Equal("sales_proforma_customer_invalid", invalidCustomer.Code);

        var invalidName = Assert.Throws<DomainException>(() => SalesProforma.Create(Guid.NewGuid(), TenantId,
            CustomerId, " ", Today, Today, null, DateTimeOffset.UtcNow, [line]));
        Assert.Equal("sales_proforma_customer_invalid", invalidName.Code);

        var noLines = Assert.Throws<DomainException>(() => SalesProforma.Create(Guid.NewGuid(), TenantId,
            CustomerId, "Cliente", Today, Today, null, DateTimeOffset.UtcNow, []));
        Assert.Equal("sales_proforma_lines_required", noLines.Code);
    }

    [Fact]
    public void Linea_de_proforma_valida_cantidad_importes_descuento_e_impuesto()
    {
        var invalidQuantity = Assert.Throws<DomainException>(() => SalesProformaLine.Create(Guid.NewGuid(),
            TenantId, Guid.NewGuid(), Guid.NewGuid(), "SKU", "Producto", true, 0m, 1m, 0m, 0m));
        Assert.Equal("sales_proforma_quantity_invalid", invalidQuantity.Code);

        var invalidPrecision = Assert.Throws<DomainException>(() => SalesProformaLine.Create(Guid.NewGuid(),
            TenantId, Guid.NewGuid(), Guid.NewGuid(), "SKU", "Producto", true, 1.00001m, 1m, 0m, 0m));
        Assert.Equal("sales_proforma_quantity_invalid", invalidPrecision.Code);

        var invalidAmounts = Assert.Throws<DomainException>(() => SalesProformaLine.Create(Guid.NewGuid(),
            TenantId, Guid.NewGuid(), Guid.NewGuid(), "SKU", "Producto", true, 1m, -1m, 0m, 0m));
        Assert.Equal("sales_proforma_amount_invalid", invalidAmounts.Code);

        var invalidDiscount = Assert.Throws<DomainException>(() => SalesProformaLine.Create(Guid.NewGuid(),
            TenantId, Guid.NewGuid(), Guid.NewGuid(), "SKU", "Producto", true, 1m, 1m, 1.001m, 0m));
        Assert.Equal("sales_proforma_amount_invalid", invalidDiscount.Code);

        var exceededSubtotal = Assert.Throws<DomainException>(() => SalesProformaLine.Create(Guid.NewGuid(),
            TenantId, Guid.NewGuid(), Guid.NewGuid(), "SKU", "Producto", true, 1m, 1m, 1.01m, 0m));
        Assert.Equal("sales_proforma_discount_invalid", exceededSubtotal.Code);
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
    public void Pedido_valida_estado_de_proforma_contado_y_aprobación()
    {
        var expired = SalesProforma.Create(Guid.NewGuid(), TenantId, CustomerId, "Cliente",
            Today, Today, null, DateTimeOffset.UtcNow, [CreateProformaLine()]);
        var expiredOrder = Assert.Throws<DomainException>(() => SalesOrder.Create(Guid.NewGuid(), TenantId,
            expired, Today.AddDays(1), false, false, null, null, DateTimeOffset.UtcNow));
        Assert.Equal("sales_proforma_not_convertible", expiredOrder.Code);

        var cashDueDate = Assert.Throws<DomainException>(() => SalesOrder.Create(Guid.NewGuid(), TenantId,
            CreateProforma(), Today, false, false, Today, null, DateTimeOffset.UtcNow));
        Assert.Equal("sales_order_cash_due_date_invalid", cashDueDate.Code);

        var proforma = CreateProforma();
        _ = SalesOrder.Create(Guid.NewGuid(), TenantId, proforma, Today, false, false, null, null, DateTimeOffset.UtcNow);
        var alreadyConverted = Assert.Throws<DomainException>(() => SalesOrder.Create(Guid.NewGuid(), TenantId,
            proforma, Today, false, false, null, null, DateTimeOffset.UtcNow));
        Assert.Equal("sales_proforma_not_convertible", alreadyConverted.Code);

        var approvedOrder = CreateApprovedOrder();
        var reviewInvalidState = Assert.Throws<DomainException>(() =>
            approvedOrder.Review(true, null, Guid.NewGuid(), DateTimeOffset.UtcNow));
        Assert.Equal("sales_order_review_state_invalid", reviewInvalidState.Code);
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
    public void Linea_de_pedido_valida_cantidad_descuento_y_saldos_entregados()
    {
        var line = Assert.Single(CreateApprovedOrder().Lines);
        var invalidQuantity = Assert.Throws<DomainException>(() => line.Deliver(0m, 0m));
        Assert.Equal("sales_order_overdelivery", invalidQuantity.Code);
        var invalidPrecision = Assert.Throws<DomainException>(() => line.Deliver(1.00001m, 0m));
        Assert.Equal("sales_order_overdelivery", invalidPrecision.Code);
        var invalidDiscount = Assert.Throws<DomainException>(() => line.Deliver(1m, 0.001m));
        Assert.Equal("sales_order_discount_allocation_invalid", invalidDiscount.Code);

        line.Deliver(2m, 0m);
        Assert.Equal(2m, line.DeliveredQuantity);
        Assert.Equal(4m, line.PendingQuantity);
    }

    [Fact]
    public void Pedido_entregado_no_admite_cierre_y_delivery_asigna_venta()
    {
        var order = CreateApprovedOrder();
        var line = Assert.Single(order.Lines);
        var delivery = CreateDelivery(order.Id, line, line.Quantity, "delivery-completa");
        order.AddDelivery(delivery);
        Assert.Equal(SalesOrderStatus.Entregado, order.Status);
        delivery.SetSale(Guid.NewGuid());
        Assert.NotNull(delivery.SaleId);

        var closeError = Assert.Throws<DomainException>(() =>
            order.Close("Ya entregado", Guid.NewGuid(), DateTimeOffset.UtcNow));
        Assert.Equal("sales_order_close_state_invalid", closeError.Code);
    }

    [Fact]
    public void Pedido_parcial_exige_motivo_para_cancelar_saldo()
    {
        var order = CreateApprovedOrder();
        var line = Assert.Single(order.Lines);
        order.AddDelivery(CreateDelivery(order.Id, line, 1m, "delivery-parcial"));

        var closeError = Assert.Throws<DomainException>(() =>
            order.Close(" ", Guid.NewGuid(), DateTimeOffset.UtcNow));

        Assert.Equal("sales_order_close_reason_required", closeError.Code);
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
