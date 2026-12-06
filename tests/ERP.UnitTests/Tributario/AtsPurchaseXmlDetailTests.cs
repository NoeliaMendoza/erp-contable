using System.Xml.Linq;
using ERP.Modules.Purchases.Models;
using ERP.Modules.Purchases.Services;
using ERP.Tributario.Identification;
using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsPurchaseXmlDetailTests
{
    private static readonly DateOnly Day = new(2026, 9, 5);

    [Fact]
    public void Valida_compra_con_retenciones_de_renta_e_iva_del_mismo_comprobante()
    {
        var fiscal = Invoice() with
        {
            IncomeWithholding = new(Day, "001", "001", "000000002", "1234567890", [new("312", 10m, 2m, 0.20m)]),
            VatWithholding = new(Day, "001", "001", "000000002", "1234567890", [new("1", 1.50m, 30m, 0.45m)]),
        };
        var id = Guid.NewGuid();
        var (detail, issue) = PurchaseAtsXmlDetail.Build(id, Day, "01", fiscal);
        Assert.Null(issue);
        Assert.NotNull(detail);
        Assert.Equal(id, detail.Origin!.DocumentId);
        Assert.Equal("0.45", detail.Element.Element("valorRetBienes")?.Value);
        Assert.Equal("0.20", detail.Element.Element("air")?.Element("detalleAir")?.Element("valRetAir")?.Value);
        const string informant = "1799999990001";
        var informantId = EcuadorIdValidator.ValidateRuc(informant);
        var supplierId = EcuadorIdValidator.ValidateRuc(fiscal.SupplierIdentificationNumber);
        Assert.True(informantId.IsValid);
        Assert.Empty(informantId.Warnings);
        Assert.True(supplierId.IsValid);
        Assert.Empty(supplierId.Warnings);
        var period = new AtsXmlPeriod(new(informant, "EMPRESA FICTICIA ATS"), Day, 0m, [new("001", 0m)], [detail], []);
        var generated = AtsXmlGenerator.Generate(period);
        Assert.Empty(generated.Issues);
        using var stream = new MemoryStream(Assert.IsType<byte[]>(generated.Content));
        var actual = XDocument.Load(stream);
        var expected = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ats-2026-09-compra-retenciones-sintetico.xml"));
        Assert.True(XNode.DeepEquals(expected.Root, actual.Root), actual.ToString());
    }

    [Fact]
    public void Emite_formas_de_pago_solo_al_superar_el_umbral()
    {
        var fiscal = Invoice() with { TaxedBase = 500m, Vat = 0m, DocumentTotal = 500m };
        var (atThreshold, atIssue) = PurchaseAtsXmlDetail.Build(Guid.NewGuid(), Day, "01", fiscal);
        Assert.Null(atIssue);
        Assert.Null(atThreshold!.Element.Element("formasDePago"));
        Assert.Equal("0.00", atThreshold.Element.Element("totbasesImpReemb")?.Value);

        var above = fiscal with { TaxedBase = 500.01m, DocumentTotal = 500.01m };
        var (aboveThreshold, aboveIssue) = PurchaseAtsXmlDetail.Build(Guid.NewGuid(), Day, "01", above);
        Assert.Null(aboveIssue);
        Assert.Equal("01", aboveThreshold!.Element.Element("formasDePago")?.Element("formaPago")?.Value);
    }

    [Fact]
    public void Bloquea_la_clasificacion_ausente_y_retenciones_de_otro_mes()
    {
        var fiscal = Invoice();
        var id = Guid.NewGuid();
        Assert.Equal("ats_purchase_classification_missing",
            PurchaseAtsXmlDetail.Build(id, Day, "01", fiscal with { RelatedParty = null }).Issue?.Code);
        Assert.Equal("ats_purchase_classification_missing",
            PurchaseAtsXmlDetail.Build(id, Day, "01", fiscal with { WithholdingsComplete = false }).Issue?.Code);

        var late = fiscal with
        {
            IncomeWithholding = new(Day.AddMonths(1), "001", "001", "000000002", "1234567890", [new("312", 10m, 2m, 0.20m)]),
        };
        Assert.Equal("ats_purchase_withholding_outside_period", PurchaseAtsXmlDetail.Build(id, Day, "01", late).Issue?.Code);
    }

    private static PurchaseFiscalDocument Invoice() =>
        new("01", "06", Day, "001", "001", "000000001", "1234567890",
            0m, 0m, 10m, 0m, 0m, 1.50m, 11.50m, "04", "1799999974001", ["01"],
            RelatedParty: false, ResidentPayment: true, WithholdingsComplete: true);
}
