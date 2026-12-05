using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Models;

namespace ERP.UnitTests.Inventory;

public sealed class TraceabilityModelTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Warehouse = Guid.NewGuid();
    private static readonly Guid ProductId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Expiration = new(2027, 1, 31);
    private static readonly Guid DocumentId = Guid.NewGuid();

    [Fact]
    public void Lote_exige_vencimiento_y_codigo_valido()
    {
        Assert.Equal("inventory_lot_expiration_required",
            Assert.Throws<DomainException>(() => StockLotBalance.Create(Guid.NewGuid(), Tenant, Warehouse, ProductId, "L1", default, Now)).Code);
        Assert.Equal("inventory_lot_code_invalid",
            Assert.Throws<DomainException>(() => StockLotBalance.NormalizeCode("L 1")).Code);
        Assert.Equal("inventory_lot_code_invalid",
            Assert.Throws<DomainException>(() => StockLotBalance.NormalizeCode(null)).Code);
        Assert.Equal("L-1/A", StockLotBalance.NormalizeCode(" l-1/a "));
    }

    [Fact]
    public void Lote_rechaza_otro_vencimiento_para_el_mismo_codigo()
    {
        var lot = Lot();

        lot.EnsureSameExpiration(null);
        lot.EnsureSameExpiration(Expiration);
        Assert.Equal("inventory_lot_expiration_mismatch",
            Assert.Throws<DomainException>(() => lot.EnsureSameExpiration(Expiration.AddDays(1))).Code);
    }

    [Fact]
    public void Lote_promedia_el_costo_de_recepcion()
    {
        var lot = Lot();

        lot.Receive(2m, 10m, Now);
        lot.Receive(2m, 20m, Now);

        Assert.Equal(4m, lot.QuantityOnHand);
        Assert.Equal(15m, lot.ReceiptUnitCost);
        Assert.Equal(Now, lot.UpdatedAtUtc);
    }

    [Theory]
    [InlineData(0, 1, "inventory_quantity_invalid")]
    [InlineData(1, -1, "inventory_unit_cost_invalid")]
    [InlineData(1, 0.12345, "inventory_unit_cost_invalid")]
    public void Lote_rechaza_recepcion_invalida(decimal quantity, decimal unitCost, string code)
    {
        Assert.Equal(code, Assert.Throws<DomainException>(() => Lot().Receive(quantity, unitCost, Now)).Code);
    }

    [Fact]
    public void Lote_despacha_solo_vigente_y_con_saldo()
    {
        var lot = Lot();
        lot.Receive(3m, 1m, Now);

        Assert.Equal("inventory_quantity_invalid",
            Assert.Throws<DomainException>(() => lot.Issue(0m, Expiration, Now)).Code);
        Assert.Equal("inventory_lot_expired",
            Assert.Throws<DomainException>(() => lot.Issue(1m, Expiration.AddDays(1), Now)).Code);
        Assert.Equal("inventory_lot_insufficient_stock",
            Assert.Throws<DomainException>(() => lot.Issue(4m, Expiration, Now)).Code);

        lot.Issue(2m, Expiration, Now);
        Assert.Equal(1m, lot.QuantityOnHand);
    }

    [Fact]
    public void Lote_vacio_recupera_costo_historico_en_devolucion_de_venta()
    {
        var lot = Lot();

        Assert.Equal("inventory_quantity_invalid",
            Assert.Throws<DomainException>(() => lot.RestoreFromSaleReturn(-1m, 7m, Now)).Code);
        lot.RestoreFromSaleReturn(2m, 7m, Now);
        lot.RestoreFromSaleReturn(1m, 9m, Now);

        Assert.Equal(3m, lot.QuantityOnHand);
        Assert.Equal(7m, lot.ReceiptUnitCost);
    }

    [Fact]
    public void Lote_descuenta_devolucion_a_proveedor_con_saldo()
    {
        var lot = Lot();
        lot.Receive(2m, 1m, Now);

        Assert.Equal("inventory_quantity_invalid",
            Assert.Throws<DomainException>(() => lot.DeductPurchaseReturn(0m, Now)).Code);
        Assert.Equal("inventory_lot_insufficient_stock",
            Assert.Throws<DomainException>(() => lot.DeductPurchaseReturn(3m, Now)).Code);

        lot.DeductPurchaseReturn(2m, Now);
        Assert.Equal(0m, lot.QuantityOnHand);
        Assert.Equal(Now, lot.UpdatedAtUtc);
    }

    [Fact]
    public void Serie_se_vende_una_vez_en_su_bodega_y_vuelve_con_devolucion()
    {
        var serial = Serial();
        Assert.Equal("SN-1", serial.SerialNumber);
        Assert.Equal(ProductSerialStatus.Available, serial.Status);

        Assert.Equal("inventory_serial_wrong_warehouse",
            Assert.Throws<DomainException>(() => serial.Issue(Guid.NewGuid(), Now)).Code);
        Assert.Equal("inventory_return_serial_invalid_state",
            Assert.Throws<DomainException>(() => serial.RestoreFromSaleReturn(Warehouse, Now)).Code);

        serial.Issue(Warehouse, Now);
        Assert.Equal(ProductSerialStatus.Sold, serial.Status);
        Assert.Equal("inventory_serial_already_sold",
            Assert.Throws<ConflictException>(() => serial.Issue(Warehouse, Now)).Code);

        var otherWarehouse = Guid.NewGuid();
        serial.RestoreFromSaleReturn(otherWarehouse, Now);
        Assert.Equal(ProductSerialStatus.Available, serial.Status);
        Assert.Equal(otherWarehouse, serial.WarehouseId);
    }

    [Fact]
    public void Serie_devuelta_a_proveedor_deja_de_estar_disponible()
    {
        var serial = Serial();

        Assert.Equal("inventory_serial_not_available",
            Assert.Throws<DomainException>(() => serial.ReturnToSupplier(Guid.NewGuid(), Now)).Code);
        serial.ReturnToSupplier(Warehouse, Now);

        Assert.Equal(ProductSerialStatus.ReturnedToSupplier, serial.Status);
        Assert.Equal("inventory_serial_not_available",
            Assert.Throws<DomainException>(() => serial.ReturnToSupplier(Warehouse, Now)).Code);
        Assert.Equal("inventory_serial_not_available",
            Assert.Throws<DomainException>(() => serial.Issue(Warehouse, Now)).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("SN 1")]
    [InlineData(null)]
    public void Serie_invalida_se_rechaza(string? serialNumber)
    {
        Assert.Equal("inventory_serial_invalid", Assert.Throws<DomainException>(() => ProductSerial.Normalize(serialNumber)).Code);
    }

    [Fact]
    public void Movimiento_por_lote_compara_lotes_normalizados()
    {
        var movement = MovementWithLots(InventoryMovementKind.Entrada, "stock-adjustment");

        Assert.True(movement.HasSameContentAs(Request(movement, [new InventoryLotAllocation(" l1 ", 2m, Expiration), new InventoryLotAllocation("L2", 1m)])));
        Assert.False(movement.HasSameContentAs(Request(movement, [new InventoryLotAllocation("L1", 3m, Expiration)])));
        Assert.False(movement.HasSameContentAs(Request(movement, [new InventoryLotAllocation("L1", 1m, Expiration), new InventoryLotAllocation("L2", 2m, Expiration)])));
        Assert.False(movement.HasSameContentAs(Request(movement, [new InventoryLotAllocation("L1", 2m, Expiration.AddDays(1)), new InventoryLotAllocation("L2", 1m)])));
        Assert.False(movement.HasSameContentAs(Request(movement, [null!, new InventoryLotAllocation("L2", 1m)])));
        Assert.False(movement.HasSameContentAs(Request(movement, null)));
        Assert.False(movement.HasSameContentAs(Request(movement, null, ["S1"])));
    }

    [Fact]
    public void Salida_y_devolucion_sin_lotes_coinciden_con_la_asignacion_guardada()
    {
        var sale = MovementWithLots(InventoryMovementKind.Salida, "sale");
        var stockReturn = MovementWithLots(InventoryMovementKind.Entrada, "stock-return");

        Assert.True(sale.HasSameContentAs(Request(sale, null)));
        Assert.True(stockReturn.HasSameContentAs(Request(stockReturn, null)));
    }

    [Fact]
    public void Movimiento_serializado_compara_series_sin_importar_orden_ni_mayusculas()
    {
        var movement = InventoryMovement.Create(Guid.NewGuid(), Tenant, BaseRequest(InventoryMovementKind.Entrada, "stock-adjustment", 2m, null, null), Now, null);
        var line = InventoryMovementLineEntity.Create(Tenant, movement.Id, 1, ProductId, 2m, new StockChange(1m, 2m, 2m, 1m, 1));
        line.AddSerialDetail(InventoryMovementSerialDetail.Create(Tenant, movement.Id, line.Id, ProductId, Serial("SN-1")));
        line.AddSerialDetail(InventoryMovementSerialDetail.Create(Tenant, movement.Id, line.Id, ProductId, Serial("SN-2")));
        movement.AddLine(line);

        Assert.True(movement.HasSameContentAs(Request(movement, null, ["sn-2", " sn-1 "])));
        Assert.False(movement.HasSameContentAs(Request(movement, null, ["SN-1"])));
        Assert.Equal(["SN-1", "SN-2"], line.Serials.Select(s => s.SerialNumber));
    }

    private static InventoryMovement MovementWithLots(InventoryMovementKind kind, string documentType)
    {
        var movement = InventoryMovement.Create(Guid.NewGuid(), Tenant, BaseRequest(kind, documentType, 3m, null, null), Now, null);
        var line = InventoryMovementLineEntity.Create(Tenant, movement.Id, 1, ProductId, 3m, new StockChange(1m, 3m, 3m, 1m, 1));
        var l1 = Lot("L1");
        l1.Receive(2m, 4m, Now);
        var l2 = Lot("L2");
        line.AddLotDetail(InventoryMovementLotDetail.Create(Tenant, movement.Id, line.Id, ProductId, l1, 2m));
        line.AddLotDetail(InventoryMovementLotDetail.Create(Tenant, movement.Id, line.Id, ProductId, l2, 1m));
        movement.AddLine(line);
        Assert.Equal(4m, line.Lots[0].ReceiptUnitCost);
        Assert.Equal(l1.Id, line.Lots[0].LotId);
        return movement;
    }

    private static InventoryMovementRequest Request(InventoryMovement movement, IReadOnlyList<InventoryLotAllocation>? lots, IReadOnlyList<string>? serials = null) =>
        new(movement.IdempotencyKey, movement.SourceModule, movement.SourceDocumentType, movement.SourceDocumentId, movement.WarehouseId,
            movement.Kind, movement.MovementDate,
            [new InventoryMovementLine(ProductId, movement.Lines[0].Quantity, movement.Lines[0].UnitCost, lots, serials)]);

    private static InventoryMovementRequest BaseRequest(InventoryMovementKind kind, string documentType, decimal quantity,
        IReadOnlyList<InventoryLotAllocation>? lots, IReadOnlyList<string>? serials) =>
        new("test:key", "inventory", documentType, DocumentId, Warehouse, kind, new DateOnly(2026, 12, 5),
            [new InventoryMovementLine(ProductId, quantity, 1m, lots, serials)]);

    private static StockLotBalance Lot(string code = "L1") =>
        StockLotBalance.Create(Guid.NewGuid(), Tenant, Warehouse, ProductId, code, Expiration, Now);

    private static ProductSerial Serial(string serialNumber = " sn-1 ") =>
        ProductSerial.Create(Guid.NewGuid(), Tenant, ProductId, Warehouse, serialNumber, 10m, Now);
}
