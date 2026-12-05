using System.Xml.Linq;
using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsSchemaValidatorTests
{
    private const string Sample = """
        <iva>
          <TipoIDInformante>R</TipoIDInformante>
          <IdInformante>1790000000001</IdInformante>
          <razonSocial>EMPRESA DE PRUEBA</razonSocial>
          <Anio>2026</Anio>
          <Mes>09</Mes>
          <codigoOperativo>IVA</codigoOperativo>
        </iva>
        """;

    [Fact]
    public void Valida_un_xml_sintetico_con_el_xsd_oficial()
    {
        Assert.Empty(AtsSchemaValidator.Validate(XDocument.Parse(Sample)));
    }

    [Fact]
    public void Detecta_un_codigo_obligatorio_ausente()
    {
        var document = XDocument.Parse(Sample);
        document.Root!.Element("codigoOperativo")!.Remove();
        Assert.NotEmpty(AtsSchemaValidator.Validate(document));
    }

    [Fact]
    public void Informa_la_linea_del_mes_invalido()
    {
        var document = XDocument.Parse(Sample.Replace("<Mes>09</Mes>", "<Mes>13</Mes>", StringComparison.Ordinal),
            LoadOptions.SetLineInfo);
        var issue = Assert.Single(AtsSchemaValidator.Validate(document));
        Assert.Equal(6, issue.Line);
        Assert.True(issue.Column > 0);
    }
}
