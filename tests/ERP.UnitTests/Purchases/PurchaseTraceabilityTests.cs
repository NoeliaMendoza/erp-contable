using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Purchases.Models;

namespace ERP.UnitTests.Purchases;

public sealed class PurchaseTraceabilityTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Expiration = new(2027, 6, 30);

    [Fact]
    public void Linea_por_lote_normaliza_codigos_y_conserva_vencimientos()
    {
        var purchase = Create(new PurchaseLineData(Product(InventoryTrackingMode.Lot), 5m, 2m,
            Lots: [new InventoryLotAllocation(" l-01 ", 3m, Expiration), new InventoryLotAllocation("L-02", 2m, Expiration.AddDays(10))]));

        var line = Assert.Single(purchase.Lines);
        Assert.Equal(["L-01", "L-02"], line.Lots.Select(l => l.LotCode));
        Assert.Equal(5m, line.Lots.Sum(l => l.Quantity));
        Assert.All(line.Lots, lot =>
        {
            Assert.Equal(Tenant, lot.TenantId);
            Assert.Equal(purchase.Id, lot.PurchaseId);
            Assert.Equal(line.Id, lot.PurchaseLineId);
            Assert.NotEqual(Guid.Empty, lot.Id);
        });
        Assert.Equal(Expiration, line.Lots[0].ExpirationDate);
        Assert.Empty(line.Serials);
    }

    [Fact]
    public void Linea_serializada_normaliza_una_serie_por_unidad()
    {
        var purchase = Create(new PurchaseLineData(Product(InventoryTrackingMode.Serial), 2m, 10m,
            SerialNumbers: [" sn-1 ", "SN-2"]));

        var line = Assert.Single(purchase.Lines);
        Assert.Equal(["SN-1", "SN-2"], line.Serials.Select(s => s.SerialNumber));
        Assert.All(line.Serials, serial =>
        {
            Assert.Equal(Tenant, serial.TenantId);
            Assert.Equal(purchase.Id, serial.PurchaseId);
            Assert.Equal(line.Id, serial.PurchaseLineId);
            Assert.NotEqual(Guid.Empty, serial.Id);
        });
        Assert.Empty(line.Lots);
    }

    private static readonly (InventoryTrackingMode Mode, decimal Quantity, InventoryLotAllocation[]? Lots, string[]? Serials, string Code)[] InvalidLines =
    [
        (InventoryTrackingMode.None, 1m, [new InventoryLotAllocation("L1", 1m, Expiration)], null, "inventory_tracking_not_enabled"),
        (InventoryTrackingMode.None, 1m, null, ["S1"], "inventory_tracking_not_enabled"),
        (InventoryTrackingMode.Lot, 1m, null, ["S1"], "inventory_serial_not_enabled"),
        (InventoryTrackingMode.Lot, 1m, null, null, "inventory_lot_required"),
        (InventoryTrackingMode.Lot, 1m, [], null, "inventory_lot_required"),
        (InventoryTrackingMode.Lot, 1m, [new InventoryLotAllocation("  ", 1m, Expiration)], null, "inventory_lot_code_invalid"),
        (InventoryTrackingMode.Lot, 1m, [new InventoryLotAllocation("L#1", 1m, Expiration)], null, "inventory_lot_code_invalid"),
        (InventoryTrackingMode.Lot, 1m, [new InventoryLotAllocation(new string('A', 41), 1m, Expiration)], null, "inventory_lot_code_invalid"),
        (InventoryTrackingMode.Lot, 2m, [new InventoryLotAllocation("L1", 1m, Expiration), new InventoryLotAllocation("l1", 1m, Expiration)], null, "inventory_duplicate_lot"),
        (InventoryTrackingMode.Lot, 1m, [new InventoryLotAllocation("L1", 1m, null)], null, "inventory_lot_expiration_required"),
        (InventoryTrackingMode.Lot, 1m, [new InventoryLotAllocation("L1", 1m, default(DateOnly))], null, "inventory_lot_expiration_required"),
        (InventoryTrackingMode.Lot, 1m, [new InventoryLotAllocation("L1", 0m, Expiration)], null, "inventory_quantity_invalid"),
        (InventoryTrackingMode.Lot, 1m, [new InventoryLotAllocation("L1", 0.12345m, Expiration)], null, "inventory_quantity_invalid"),
        (InventoryTrackingMode.Lot, 3m, [new InventoryLotAllocation("L1", 1m, Expiration)], null, "inventory_lot_quantity_mismatch"),
        (InventoryTrackingMode.Serial, 1m, [new InventoryLotAllocation("L1", 1m, Expiration)], ["S1"], "inventory_lot_not_enabled"),
        (InventoryTrackingMode.Serial, 1.5m, null, ["S1"], "inventory_serial_quantity_invalid"),
        (InventoryTrackingMode.Serial, 0.5m, null, ["S1"], "inventory_serial_quantity_invalid"),
        (InventoryTrackingMode.Serial, 2m, null, null, "inventory_serial_count_mismatch"),
        (InventoryTrackingMode.Serial, 2m, null, ["S1"], "inventory_serial_count_mismatch"),
        (InventoryTrackingMode.Serial, 1m, null, ["S 1"], "inventory_serial_invalid"),
        (InventoryTrackingMode.Serial, 1m, null, [new string('S', 61)], "inventory_serial_invalid"),
    ];

    [Fact]
    public void Linea_rechaza_trazabilidad_inconsistente()
    {
        Assert.All(InvalidLines, c =>
        {
            var error = Assert.Throws<DomainException>(() =>
                Create(new PurchaseLineData(Product(c.Mode), c.Quantity, 1m, c.Lots, c.Serials)));
            Assert.Equal(c.Code, error.Code);
        });
    }

    [Fact]
    public void Linea_rechaza_series_repetidas_como_conflicto()
    {
        var error = Assert.Throws<ConflictException>(() =>
            Create(new PurchaseLineData(Product(InventoryTrackingMode.Serial), 2m, 1m, SerialNumbers: ["sn-1", "SN-1"])));

        Assert.Equal("inventory_serial_duplicated", error.Code);
    }

    [Fact]
    public void Linea_sin_trazabilidad_acepta_listas_vacias()
    {
        var purchase = Create(new PurchaseLineData(Product(InventoryTrackingMode.None), 1m, 1m, [], []));

        var line = Assert.Single(purchase.Lines);
        Assert.Empty(line.Lots);
        Assert.Empty(line.Serials);
    }

    private static Purchase Create(PurchaseLineData line) =>
        Purchase.Create(Guid.NewGuid(), Tenant, "C-LOT", Guid.NewGuid(), "Proveedor", new DateOnly(2026, 12, 5),
            Guid.NewGuid(), [line], Now, null);

    private static ProductSummary Product(InventoryTrackingMode mode) => new(Guid.NewGuid(), "MED-001", "Medicamento", false, "UND", true,
        VatTreatment.ZeroRated, true, null, 0m, 1m, mode);
}
