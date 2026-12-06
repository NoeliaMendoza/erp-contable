using ERP.BuildingBlocks.Domain;
using ERP.Modules.Sales.Services;

namespace ERP.UnitTests.Sales;

public sealed class SaleServiceTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(15, "4")]
    public void Resuelve_codigo_sri_para_tarifas_de_iva_soportadas(int percentage, string expected)
    {
        Assert.Equal(expected, SaleService.ResolveSriVatPercentageCode(percentage));
    }

    [Fact]
    public void Rechaza_tarifa_de_iva_sin_codigo_sri_verificado()
    {
        var exception = Assert.Throws<DomainException>(() => SaleService.ResolveSriVatPercentageCode(12m));

        Assert.Equal("sales_sri_tax_rate_unmapped", exception.Code);
    }

    [Fact]
    public void Exige_direccion_del_establecimiento_para_simular_factura()
    {
        Assert.Equal("Av. Central 123", SaleService.RequireIssuerAddress("Av. Central 123"));

        var exception = Assert.Throws<DomainException>(() => SaleService.RequireIssuerAddress("  "));

        Assert.Equal("sales_issuer_address_missing", exception.Code);
    }
}
