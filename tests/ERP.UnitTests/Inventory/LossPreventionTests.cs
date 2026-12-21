using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using ERP.Modules.Inventory.Services;

namespace ERP.UnitTests.Inventory;

public sealed class LossPreventionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 21);
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 15, 0, 0, TimeSpan.Zero);

    private static LossPreventionRules.LotInput Lot(string code, int daysToExpire, decimal quantity) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Matriz", code, Today.AddDays(daysToExpire), quantity);

    [Fact]
    public void Proyeccion_fefo_vende_primero_el_lote_que_vence_antes()
    {
        // 1 unidad al día: en 10 días se venden 10 del lote A; el lote B (vence en 30) recibe solo la demanda restante.
        var projection = LossPreventionRules.ProjectLots([Lot("B", 30, 50m), Lot("A", 10, 25m)], 1m, Today);

        Assert.Equal(["A", "B"], projection.Select(p => p.Lot.LotCode));
        Assert.Equal(10m, projection[0].ProjectedSold);
        Assert.Equal(15m, projection[0].QuantityAtRisk);
        Assert.Equal(20m, projection[1].ProjectedSold);
        Assert.Equal(30m, projection[1].QuantityAtRisk);
    }

    [Fact]
    public void Lote_vencido_queda_todo_en_riesgo_y_no_consume_demanda()
    {
        var projection = LossPreventionRules.ProjectLots([Lot("V", -2, 8m), Lot("N", 5, 4m)], 1m, Today);

        Assert.Equal(8m, projection[0].QuantityAtRisk);
        Assert.Equal(0m, projection[0].ProjectedSold);
        Assert.Equal(4m, projection[1].ProjectedSold);
        Assert.Equal(0m, projection[1].QuantityAtRisk);
    }

    [Fact]
    public void Sin_ventas_todo_el_lote_queda_en_riesgo()
    {
        var projection = LossPreventionRules.ProjectLots([Lot("A", 40, 12m)], 0m, Today);

        Assert.Equal(12m, projection[0].QuantityAtRisk);
    }

    [Theory]
    [InlineData(10, 20, 2, LossRiskSeverity.Critical)]
    [InlineData(40, 20, 12, LossRiskSeverity.High)]
    [InlineData(40, 20, 5, LossRiskSeverity.Medium)]
    [InlineData(5, 20, 0, LossRiskSeverity.Low)]
    public void Severidad_considera_dias_y_parte_en_riesgo(int days, int quantity, int atRisk, LossRiskSeverity expected) =>
        Assert.Equal(expected, LossPreventionRules.Severity(days, quantity, atRisk));

    [Fact]
    public void Descuento_recomendado_crece_cerca_del_vencimiento_y_nunca_baja_del_costo()
    {
        Assert.Equal(35m, LossPreventionRules.RecommendedDiscount(5, 10m, 6m, 10m, 2m));
        Assert.Equal(10m, LossPreventionRules.RecommendedDiscount(60, 10m, 1m, 10m, 2m));

        // Margen de 14 %: el descuento de 35 % se recorta a 14 % para no vender bajo el costo.
        Assert.Equal(14m, LossPreventionRules.RecommendedDiscount(5, 10m, 6m, 32m, 27.50m));

        // Margen de 3 %: ningún descuento útil evita la pérdida.
        Assert.Null(LossPreventionRules.RecommendedDiscount(5, 10m, 6m, 10m, 9.70m));
    }

    [Fact]
    public void Recomendacion_sin_margen_propone_alternativas_y_no_un_descuento()
    {
        var text = LossPreventionRules.ExpiringRecommendation("Balanceado", "BP-1", 20, 5m, null, null, 27.5m);

        Assert.Contains("combo", text, StringComparison.Ordinal);
        Assert.DoesNotContain("%", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Mercaderia_quieta_tiene_descuento_maximo_de_quince_por_ciento()
    {
        Assert.Equal(15m, LossPreventionRules.IdleDiscount(45m, 28m));
        Assert.Null(LossPreventionRules.IdleDiscount(10m, 9.80m));
        Assert.Contains("Nunca se ha vendido", LossPreventionRules.IdleRecommendation(9999, 336m, 15m, 38.25m), StringComparison.Ordinal);
    }

    [Fact]
    public void Calendario_comercial_calcula_fechas_moviles()
    {
        var dates2026 = CommercialCalendar.DatesOf(2026).ToDictionary(d => d.Name, d => d.Date);
        Assert.Equal(new DateOnly(2026, 11, 27), dates2026["Black Friday"]);

        var dates2027 = CommercialCalendar.DatesOf(2027).ToDictionary(d => d.Name, d => d.Date);
        Assert.Equal(new DateOnly(2027, 3, 28), CommercialCalendar.EasterSunday(2027));
        Assert.Equal(new DateOnly(2027, 2, 8), dates2027["Carnaval"]);
        Assert.Equal(new DateOnly(2027, 5, 9), dates2027["Día de la Madre"]);
    }

    [Fact]
    public void Calendario_comercial_cruza_el_cambio_de_anio()
    {
        var upcoming = CommercialCalendar.Upcoming(Today, 60);

        Assert.Equal(["Navidad", "Fin de año", "Carnaval", "Día de San Valentín"], upcoming.Select(d => d.Name));
        Assert.All(upcoming, d => Assert.False(string.IsNullOrWhiteSpace(d.Tip)));
    }

    private static Product Product(decimal price, bool active = true)
    {
        var product = ERP.Modules.Inventory.Models.Product.Create(
            Guid.NewGuid(),
            Tenant,
            new ProductData("AGRO-01", "Ivermectina 1 %", ProductKind.Product, Guid.NewGuid(), price, VatTreatment.Standard),
            Now,
            null);
        if (!active)
        {
            product.SetActive(false, Now, null);
        }

        return product;
    }

    [Fact]
    public void Oferta_calcula_precio_y_queda_vigente_solo_en_su_periodo()
    {
        var promo = ProductPromotion.Create(Tenant, Product(8.50m), 20m, 4.80m, Today, Today.AddDays(10),
            null, "Lote por vencer", null, Now, null);

        Assert.Equal(6.80m, promo.UnitPrice);
        Assert.Equal(8.50m, promo.RegularPrice);
        Assert.True(promo.IsEffectiveOn(Today));
        Assert.False(promo.IsEffectiveOn(Today.AddDays(11)));
        Assert.False(string.IsNullOrWhiteSpace(promo.Name));

        promo.Cancel(Now, null);
        Assert.False(promo.IsEffectiveOn(Today));
    }

    [Fact]
    public void Oferta_bajo_el_costo_se_rechaza_con_el_maximo_permitido()
    {
        var ex = Assert.Throws<DomainException>(() => ProductPromotion.Create(Tenant, Product(8.50m), 50m, 4.80m,
            Today, Today.AddDays(10), null, null, null, Now, null));

        Assert.Equal("promotion_below_cost", ex.Code);
        Assert.Contains("43", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(95)]
    public void Oferta_rechaza_descuentos_fuera_de_rango(double discount) =>
        Assert.Throws<DomainException>(() => ProductPromotion.Create(Tenant, Product(10m), (decimal)discount, 1m,
            Today, Today.AddDays(5), null, null, null, Now, null));

    [Fact]
    public void Oferta_rechaza_periodos_invertidos_o_demasiado_largos()
    {
        Assert.Throws<DomainException>(() => ProductPromotion.Create(Tenant, Product(10m), 10m, 1m,
            Today, Today.AddDays(-1), null, null, null, Now, null));
        Assert.Throws<DomainException>(() => ProductPromotion.Create(Tenant, Product(10m), 10m, 1m,
            Today, Today.AddDays(200), null, null, null, Now, null));
    }

    [Fact]
    public void Oferta_de_producto_inactivo_se_rechaza() =>
        Assert.Throws<DomainException>(() => ProductPromotion.Create(Tenant, Product(10m, active: false), 10m, 1m,
            Today, Today.AddDays(5), null, null, null, Now, null));
}
