using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsSalesXmlSectionTests
{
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
