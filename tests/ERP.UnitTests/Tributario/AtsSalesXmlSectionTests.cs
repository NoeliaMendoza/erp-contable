using System.Xml.Linq;
using ERP.Tributario.Identification;
using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsSalesXmlSectionTests
{
    [Fact]
    public void Genera_el_ejemplo_sintetico_del_periodo_septiembre_2026()
    {
        const string informant = "1799999990001";
        const string customer = "1799999982001";
        Assert.Empty(EcuadorIdValidator.ValidateRuc(informant).Warnings);
        Assert.True(EcuadorIdValidator.ValidateRuc(informant).IsValid);
        Assert.Empty(EcuadorIdValidator.ValidateRuc(customer).Warnings);
        Assert.True(EcuadorIdValidator.ValidateRuc(customer).IsValid);
        var month = new DateOnly(2026, 9, 1);
        var sale = new AtsSourceDocument("sale", Guid.NewGuid(), null, month.AddDays(4), 115m, 15m, [], "04")
        {
            SaleFiscalData = new(customer, "01", "F", "001", false, 0m, 0m, 100m, 15m, ["01"]),
        };
        var sales = AtsSalesXmlSection.Build([sale]);
        Assert.Empty(sales.Issues);
        Assert.Equal("18", Assert.Single(sales.Details).Element.Element("tipoComprobante")?.Value);
        var period = new AtsXmlPeriod(new(informant, "EMPRESA FICTICIA ATS"), month, 100m,
            [new("001", 100m)], [], sales.Details);
        var generated = AtsXmlGenerator.Generate(period);
        Assert.Empty(generated.Issues);
        using var stream = new MemoryStream(Assert.IsType<byte[]>(generated.Content));
        var actual = XDocument.Load(stream);
        var expected = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ats-2026-09-sintetico.xml"));
        Assert.True(XNode.DeepEquals(expected.Root, actual.Root), actual.ToString());
    }

    [Fact]
    public void Agrupa_facturas_del_cliente_y_suma_retenciones_del_periodo()
    {
        var first = Sale("01");
        var second = Sale("20");
        var withholding = Withholding(first.DocumentId);
        var section = AtsSalesXmlSection.Build([first, second, withholding]);

        Assert.Empty(section.Issues);
        var detail = Assert.Single(section.Details);
        Assert.Equal(3, detail.RelatedOrigins.Count);
        Assert.Equal("2", detail.Element.Element("numeroComprobantes")?.Value);
        Assert.Equal("20.00", detail.Element.Element("baseImpGrav")?.Value);
        Assert.Equal("3.00", detail.Element.Element("montoIva")?.Value);
        Assert.Equal("0.50", detail.Element.Element("valorRetIva")?.Value);
        Assert.Equal("0.10", detail.Element.Element("valorRetRenta")?.Value);
        Assert.Equal(["01", "20"], detail.Element.Element("formasDePago")!.Elements().Select(row => row.Value));
        var period = new AtsXmlPeriod(new("1790000000001", "EMPRESA DE PRUEBA"), first.Date, 20m,
            [new("001", 20m)], [], section.Details);
        Assert.Empty(AtsXmlGenerator.Generate(period).Issues);

        detail.Element.Element("tipoComprobante")!.Remove();
        var invalid = AtsXmlGenerator.Generate(period);
        Assert.Null(invalid.Content);
        Assert.All(detail.RelatedOrigins, origin => Assert.Contains(invalid.Issues, issue => issue.Origin == origin));
    }

    [Fact]
    public void Advierte_retencion_sin_factura_del_periodo_y_emision_sin_clasificar()
    {
        var physical = Sale("01");
        var electronic = physical with { SaleFiscalData = physical.SaleFiscalData! with { EmissionType = "E" } };
        var withheld = Withholding(Guid.NewGuid());
        var section = AtsSalesXmlSection.Build([electronic, withheld]);

        Assert.Empty(section.Details);
        Assert.Equal("ats_sale_xml_unsupported", section.Issues[electronic.DocumentId].Code);
        Assert.Equal("ats_sale_withholding_group_unavailable", section.Issues[withheld.DocumentId].Code);
    }

    private static AtsSourceDocument Sale(string paymentMethod) =>
        new("sale", Guid.NewGuid(), null, new DateOnly(2026, 12, 1), 11.50m, 1.50m, [], "04")
        {
            SaleFiscalData = new("1790000001001", "01", "F", "001", false, 0m, 0m, 10m, 1.50m, [paymentMethod]),
        };

    private static AtsSourceDocument Withholding(Guid saleId) =>
        new("saleWithholding", Guid.NewGuid(), null, new DateOnly(2026, 12, 5), 0.60m, null, [], "04", 0.10m, 0.50m, saleId);
}
