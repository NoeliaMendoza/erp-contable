using System.Text;
using System.Xml.Linq;
using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsXmlGeneratorTests
{
    private static AtsXmlPeriod CreatePeriod(AtsXmlDocumentOrigin? origin = null) =>
        new(new AtsXmlInformant("1790000000001", "EMPRESA DE PRUEBA"), new DateOnly(2026, 9, 1), 100m,
            [new AtsEstablishmentSales("001", 100m)],
            [new AtsXmlDetail(XElement.Parse("""
                <detalleCompras>
                  <codSustento>01</codSustento>
                  <tpIdProv>01</tpIdProv>
                  <idProv>1790000002001</idProv>
                  <tipoComprobante>01</tipoComprobante>
                  <parteRel>NO</parteRel>
                  <fechaRegistro>05/09/2026</fechaRegistro>
                  <establecimiento>001</establecimiento>
                  <puntoEmision>001</puntoEmision>
                  <secuencial>000000001</secuencial>
                  <fechaEmision>05/09/2026</fechaEmision>
                  <autorizacion>1234567890</autorizacion>
                  <baseNoGraIva>0.00</baseNoGraIva>
                  <baseImponible>0.00</baseImponible>
                  <baseImpGrav>25.00</baseImpGrav>
                  <baseImpExe>0.00</baseImpExe>
                  <montoIce>0.00</montoIce>
                  <montoIva>3.75</montoIva>
                  <valorRetBienes>0.00</valorRetBienes>
                  <valorRetServicios>0.00</valorRetServicios>
                  <valRetServ100>0.00</valRetServ100>
                </detalleCompras>
                """))],
            [new AtsXmlDetail(XElement.Parse("""
                <detalleVentas>
                  <tpIdCliente>04</tpIdCliente>
                  <idCliente>1790000001001</idCliente>
                  <parteRelVtas>NO</parteRelVtas>
                  <tipoComprobante>01</tipoComprobante>
                  <tipoEmision>F</tipoEmision>
                  <numeroComprobantes>1</numeroComprobantes>
                  <baseNoGraIva>0.00</baseNoGraIva>
                  <baseImponible>100.00</baseImponible>
                  <baseImpGrav>0.00</baseImpGrav>
                  <montoIva>0.00</montoIva>
                  <montoIce>0.00</montoIce>
                  <valorRetIva>0.00</valorRetIva>
                  <valorRetRenta>0.00</valorRetRenta>
                  <formasDePago><formaPago>01</formaPago></formasDePago>
                </detalleVentas>
                """), origin)]);

    [Fact]
    public void Genera_xml_utf8_valido_y_determinista()
    {
        var period = CreatePeriod();
        var result = AtsXmlGenerator.Generate(period);

        Assert.Empty(result.Issues);
        var bytes = Assert.IsType<byte[]>(result.Content);
        Assert.Equal(bytes, AtsXmlGenerator.Generate(period).Content);
        var document = XDocument.Parse(Encoding.UTF8.GetString(bytes));
        Assert.Empty(AtsSchemaValidator.Validate(document));
        Assert.Equal("09", document.Root!.Element("Mes")?.Value);
        Assert.Equal("100.00", document.Root.Element("totalVentas")?.Value);
        Assert.NotNull(document.Root.Element("compras")?.Element("detalleCompras"));
    }

    [Fact]
    public void Bloquea_codigo_ausente_y_conserva_documento_fuente()
    {
        var origin = new AtsXmlDocumentOrigin("sale", Guid.NewGuid());
        var period = CreatePeriod(origin);
        period.Sales[0].Element.Element("tipoComprobante")!.Remove();

        var result = AtsXmlGenerator.Generate(period);

        Assert.Null(result.Content);
        Assert.Contains(result.Issues, issue => issue.Origin == origin && issue.ElementPath!.StartsWith("/iva/ventas/", StringComparison.Ordinal));
    }

    [Fact]
    public void Bloquea_periodo_vacio_y_totales_inconsistentes()
    {
        var period = CreatePeriod();
        var empty = AtsXmlGenerator.Generate(period with
        {
            Purchases = [],
            Sales = [],
            TotalSales = 0m,
            Establishments = [new("001", 0m)],
        });
        var inconsistent = AtsXmlGenerator.Generate(period with { TotalSales = 99m });
        var duplicated = AtsXmlGenerator.Generate(period with { Establishments = [new("001", 50m), new("001", 50m)] });

        Assert.Null(empty.Content);
        Assert.Equal("/iva", Assert.Single(empty.Issues).ElementPath);
        Assert.Null(inconsistent.Content);
        Assert.Equal("/iva/ventasEstablecimiento", Assert.Single(inconsistent.Issues).ElementPath);
        Assert.Null(duplicated.Content);
        Assert.Equal("/iva/ventasEstablecimiento", Assert.Single(duplicated.Issues).ElementPath);
    }
}
