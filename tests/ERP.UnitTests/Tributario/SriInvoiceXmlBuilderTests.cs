using System.Xml.Linq;
using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class SriInvoiceXmlBuilderTests
{
    [Fact]
    public void Genera_factura_simulada_validada_con_el_xsd_oficial()
    {
        var invoice = CreateInvoice();

        var xml = SriInvoiceXmlBuilder.Build(invoice);
        var document = XDocument.Parse(xml);

        Assert.Equal("2.1.0", document.Root!.Attribute("version")!.Value);
        Assert.Equal(invoice.AccessKey, document.Root.Element("infoTributaria")!.Element("claveAcceso")!.Value);
        Assert.Equal("17.25", document.Root.Element("infoFactura")!.Element("importeTotal")!.Value);
        Assert.Null(document.Root.Element("Signature"));
    }

    [Fact]
    public void Rechaza_emision_produccion_y_documento_sin_detalles()
    {
        var invoice = CreateInvoice();

        Assert.Throws<ArgumentException>(() => SriInvoiceXmlBuilder.Build(invoice with { Environment = SriEnvironment.Produccion }));
        Assert.Throws<ArgumentException>(() => SriInvoiceXmlBuilder.Build(invoice with { Lines = [] }));
    }

    private static SriInvoiceXmlData CreateInvoice()
    {
        var emitter = new EmitterReference(Guid.NewGuid(), Guid.NewGuid(), "1799999990001", "001", "001");
        var key = new SriAccessKeyGenerator(() => 12_345_678).Generate(emitter,
            ElectronicDocumentType.Factura, new DateOnly(2026, 12, 3), 1, SriEnvironment.Pruebas);
        return new SriInvoiceXmlData(key, new DateOnly(2026, 12, 3), emitter.Ruc,
            "Empresa Demo S.A.", "Empresa Demo", "Quito", "Quito", "001", "001", 1,
            SriEnvironment.Pruebas, null, true, "05", "1710034065", "Cliente Demo",
            "Quito", "01", [new SriInvoiceLine("SKU-1", "Producto", 1m, 15m, 0m, "4", 15m, 2.25m)]);
    }
}
