using ERP.Tributario.Identification;
using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsIdentificationCatalogTests
{
    [Theory]
    [InlineData(EcuadorIdentificationSubject.Supplier, "04", "01")]
    [InlineData(EcuadorIdentificationSubject.Supplier, "05", "02")]
    [InlineData(EcuadorIdentificationSubject.Supplier, "06", "03")]
    [InlineData(EcuadorIdentificationSubject.Supplier, "08", "03")]
    [InlineData(EcuadorIdentificationSubject.Supplier, "07", null)]
    [InlineData(EcuadorIdentificationSubject.Customer, "04", "04")]
    [InlineData(EcuadorIdentificationSubject.Customer, "05", "05")]
    [InlineData(EcuadorIdentificationSubject.Customer, "06", "06")]
    [InlineData(EcuadorIdentificationSubject.Customer, "08", "06")]
    [InlineData(EcuadorIdentificationSubject.Customer, "07", "07")]
    [InlineData(EcuadorIdentificationSubject.Customer, null, null)]
    [InlineData(EcuadorIdentificationSubject.Customer, "99", null)]
    public void Aplica_la_tabla_segun_el_tipo_de_tercero(EcuadorIdentificationSubject subject, string? source, string? expected) =>
        Assert.Equal(expected, AtsIdentificationCatalog.FindCode(subject, source, new DateOnly(2026, 9, 1)));

    [Fact]
    public void Respeta_el_inicio_de_vigencia()
    {
        Assert.Null(AtsIdentificationCatalog.FindCode(EcuadorIdentificationSubject.Supplier, "04", new DateOnly(1999, 12, 31)));
        Assert.Equal("01", AtsIdentificationCatalog.FindCode(EcuadorIdentificationSubject.Supplier, "04", new DateOnly(2000, 1, 1)));
    }
}
