using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Sales.Models;

namespace ERP.UnitTests.Sales;

public sealed class SaleModelTests
{
    [Fact]
    public void Linea_calcula_descuento_iva_y_total_con_redondeo_monetario()
    {
        var product = new ProductSummary(Guid.NewGuid(), "S-IVA", "Servicio gravado", false, "UND", true,
            VatTreatment.Standard, false, null, 5.25m, 0m);

        var line = SaleLine.Create(Guid.NewGuid(), Guid.NewGuid(), product, 2m, 5.25m, 1m, 15m);

        Assert.Equal(9.50m, decimal.Round(line.Quantity * line.UnitPrice - line.Discount, 2));
        Assert.Equal(1.42m, line.TaxAmount);
        Assert.Equal(10.92m, line.LineTotal);
    }

    [Fact]
    public void Venta_credito_requiere_vencimiento_y_venta_contado_no_lo_admite()
    {
        var date = new DateOnly(2026, 12, 3);
        var missingDueDate = Assert.Throws<DomainException>(() => Sale.Create(Guid.NewGuid(), Guid.NewGuid(),
            "V-001", "Cliente", Guid.NewGuid(), date, "credit-missing-due", DateTimeOffset.UtcNow,
            null, isCredit: true));
        Assert.Equal("sale_due_date_invalid", missingDueDate.Code);

        var earlyDueDate = Assert.Throws<DomainException>(() => Sale.Create(Guid.NewGuid(), Guid.NewGuid(),
            "V-002", "Cliente", Guid.NewGuid(), date, "credit-early-due", DateTimeOffset.UtcNow,
            null, isCredit: true, dueDate: date.AddDays(-1)));
        Assert.Equal("sale_due_date_invalid", earlyDueDate.Code);

        var dueDateForCash = Assert.Throws<DomainException>(() => Sale.Create(Guid.NewGuid(), Guid.NewGuid(),
            "V-003", "Cliente", Guid.NewGuid(), date, "cash-due", DateTimeOffset.UtcNow,
            null, dueDate: date));
        Assert.Equal("sale_due_date_cash_invalid", dueDateForCash.Code);
    }

    [Fact]
    public void Devoluciones_parciales_agotan_base_iva_y_descuento_historicos_sin_perder_centavos()
    {
        var line = SaleLine.Create(Guid.NewGuid(), Guid.NewGuid(),
            new ProductSummary(Guid.NewGuid(), "S-001", "Servicio", true, "UND", true,
                VatTreatment.Standard, false, null, 0.37m, 0m),
            3m, 0.37m, 0.10m, 15m);

        var returns = Enumerable.Range(0, 3).Select(previous => SaleReturnAllocation.Calculate(line, previous, 1m)).ToList();

        Assert.Equal(new[] { 0.34m, 0.33m, 0.34m }, returns.Select(r => r.Subtotal));
        Assert.Equal(1.01m, returns.Sum(r => r.Subtotal));
        Assert.Equal(line.Discount, returns.Sum(r => r.Discount));
        Assert.Equal(line.TaxAmount, returns.Sum(r => r.Tax));
        Assert.Equal(line.LineTotal, returns.Sum(r => r.Total));
        Assert.Equal(1.11m, returns.Sum(r => r.GrossSubtotal));
    }

    [Fact]
    public void Centavos_asignados_por_acumulado_permiten_una_parte_en_cero_sin_superar_el_total()
    {
        var line = SaleLine.Create(Guid.NewGuid(), Guid.NewGuid(),
            new ProductSummary(Guid.NewGuid(), "S-002", "Servicio", true, "UND", true,
                VatTreatment.ZeroRated, false, null, 0.005m, 0m),
            4m, 0.005m, 0m, 0m);

        Assert.Equal(new[] { 0.01m, 0m, 0.01m, 0m },
            Enumerable.Range(0, 4).Select(previous => SaleReturnAllocation.Calculate(line, previous, 1m).Total));
        var exceeded = Assert.Throws<DomainException>(() => SaleReturnAllocation.Calculate(line, 3m, 2m));
        Assert.Equal("sale_return_quantity_exceeded", exceeded.Code);
    }

    [Fact]
    public void Cuadernos_4_a_5_totalizan_20()
    {
        var tenantId = Guid.NewGuid();
        var sale = Sale.Create(Guid.NewGuid(), tenantId, "V-001", "Cliente demo", null,
            new DateOnly(2026, 11, 19), "test-sale-1", DateTimeOffset.UtcNow, null);
        var line = SaleLine.Create(tenantId, sale.Id,
            new ProductSummary(Guid.NewGuid(), "CUAD-001", "Cuaderno", false, "UND", true,
                VatTreatment.ZeroRated, true, "7860000000017", 5m, 3m),
            4m, 5m, 0m, 0m);

        sale.AddLine(line);
        sale.SetTotals(line.Quantity * line.UnitPrice - line.Discount, line.TaxAmount);

        Assert.Equal(20m, sale.Subtotal);
        Assert.Equal(20m, sale.Total);
        Assert.Equal(0m, line.TaxAmount);
    }

    [Fact]
    public void Descuento_mayor_al_importe_es_rechazado()
    {
        var tenantId = Guid.NewGuid();
        var ex = Assert.Throws<DomainException>(() => SaleLine.Create(tenantId, Guid.NewGuid(),
            new ProductSummary(Guid.NewGuid(), "CUAD-001", "Cuaderno", false, "UND", true,
                VatTreatment.Standard, true, null, 5m, 3m),
            1m, 5m, 6m, 15m));

        Assert.Equal("sale_discount_too_high", ex.Code);
    }
}
