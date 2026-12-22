using ERP.Frontend.Modules.Inventory;

namespace ERP.UnitTests.Frontend;

/// <summary>Textos en español de las órdenes de producción en la pantalla de Producción.</summary>
public sealed class ProductionOrderLabelsTests
{
    [Theory]
    [InlineData("Draft", "Borrador")]
    [InlineData("Completed", "Cerrada")]
    [InlineData("Cancelled", "Cancelada")]
    [InlineData("Otro", "Otro")]
    public void StatusLabel_traduce_el_estado(string status, string expected) =>
        Assert.Equal(expected, Order(status).StatusLabel);

    [Fact]
    public void DetailLabel_resume_la_orden_en_una_linea() =>
        Assert.Equal("Receta REC-01, Bodega principal, 21/12/2026. Cantidad 10,00, costo estimado USD 152,50",
            Order("Draft").DetailLabel);

    private static ProductionOrderSummary Order(string status) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "REC-01", 1, Guid.NewGuid(), "PT-01", "Balanceado propio", Guid.NewGuid(),
            "Bodega principal", new DateOnly(2026, 12, 21), status, 10m, 152.5m, null, null, DateTimeOffset.UnixEpoch);
}
