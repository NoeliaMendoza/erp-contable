using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsVatWithholdingCatalogTests
{
    [Theory]
    [InlineData("9", 10, 2015, 6)]
    [InlineData("10", 20, 2015, 6)]
    [InlineData("1", 30, 2002, 1)]
    [InlineData("11", 50, 2016, 1)]
    [InlineData("2", 70, 2002, 1)]
    [InlineData("3", 100, 2002, 1)]
    public void Respeta_la_vigencia_y_el_porcentaje_del_catalogo(string code, int rate, int year, int month)
    {
        var start = new DateOnly(year, month, 1);
        Assert.Null(AtsVatWithholdingCatalog.Validate(code, start, 100m, rate, rate));
        Assert.Equal("ats_vat_withholding_code_invalid", AtsVatWithholdingCatalog.Validate(code, start.AddDays(-1), 100m, rate, rate)?.Code);
    }

    [Fact]
    public void Distingue_porcentaje_incorrecto_de_importe_inconsistente()
    {
        var date = new DateOnly(2026, 12, 5);
        Assert.Equal("ats_vat_withholding_rate_invalid", AtsVatWithholdingCatalog.Validate("1", date, 10m, 20m, 2m)?.Code);
        Assert.Equal("ats_vat_withholding_total_mismatch", AtsVatWithholdingCatalog.Validate("1", date, 10m, 30m, 2m)?.Code);
    }
}
