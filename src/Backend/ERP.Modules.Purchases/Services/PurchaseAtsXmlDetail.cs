using System.Globalization;
using System.Xml.Linq;
using ERP.Modules.Purchases.Models;
using ERP.Tributario.Sri;

namespace ERP.Modules.Purchases.Services;

internal static class PurchaseAtsXmlDetail
{
    private static readonly DateOnly ReimbursementBaseRequiredFrom = new(2015, 3, 1);

    internal static (AtsXmlDetail? Detail, AtsIssue? Issue) Build(Guid id, DateOnly date, string? identificationCode,
        PurchaseFiscalDocument fiscal)
    {
        if (fiscal.RelatedParty is not { } relatedParty || fiscal.ResidentPayment is null || fiscal.WithholdingsComplete != true)
            return Block("ats_purchase_classification_missing", "Declare si el proveedor es parte relacionada y residente, y confirme el registro de sus retenciones.");

        if (fiscal.DocumentType != "01" || identificationCode != "01" || fiscal.ResidentPayment != true)
            return Block("ats_purchase_xml_unsupported", "La generación inicial admite facturas de proveedores residentes identificados con RUC.");

        if (fiscal.NotSubjectBase + fiscal.ZeroRateBase + fiscal.TaxedBase + fiscal.ExemptBase + fiscal.Ice + fiscal.Vat != fiscal.DocumentTotal)
            return Block("ats_purchase_fiscal_totals_inconsistent", "Las bases, el IVA y el ICE deben coincidir con el total fiscal.");

        var air = fiscal.IncomeWithholding;
        var vat = fiscal.VatWithholding;
        var airHeader = air is null ? null : new WithholdingHeader(air.IssueDate, air.Establishment, air.EmissionPoint, air.Sequential, air.Authorization);
        var vatHeader = vat is null ? null : new WithholdingHeader(vat.IssueDate, vat.Establishment, vat.EmissionPoint, vat.Sequential, vat.Authorization);
        var header = airHeader ?? vatHeader;
        if (airHeader is not null && vatHeader is not null && airHeader != vatHeader)
            return Block("ats_purchase_withholding_documents_differ", "Falta clasificar la compra con comprobantes de retención de renta e IVA distintos.");
        if (header is not null && (header.Date.Year != date.Year || header.Date.Month != date.Month))
            return Block("ats_purchase_withholding_outside_period", "Falta clasificar la retención de compra emitida en otro mes.");

        var taxes = vat?.Lines.ToLookup(row => row.Code) ?? Enumerable.Empty<PurchaseVatWithholdingLine>().ToLookup(row => row.Code);
        var paymentMethods = fiscal.PaymentMethodCodes ?? [];
        var reportPaymentMethods = AtsPaymentMethods.RequiresPurchasePaymentMethods(fiscal.IssueDate, fiscal.DocumentTotal);
        var paymentElement = reportPaymentMethods && paymentMethods.Count > 0
            ? new XElement("formasDePago", paymentMethods.Select(code => new XElement("formaPago", code)))
            : null;
        // El detalle generado corresponde a facturas ordinarias, sin operaciones de reembolso.
        var reimbursementBase = date >= ReimbursementBaseRequiredFrom ? Money("totbasesImpReemb", 0m) : null;
        var element = new XElement("detalleCompras",
            new XElement("codSustento", fiscal.SupportCode),
            new XElement("tpIdProv", identificationCode),
            new XElement("idProv", fiscal.SupplierIdentificationNumber),
            new XElement("tipoComprobante", fiscal.DocumentType),
            new XElement("parteRel", relatedParty ? "SI" : "NO"),
            new XElement("fechaRegistro", FormatDate(date)),
            new XElement("establecimiento", fiscal.Establishment),
            new XElement("puntoEmision", fiscal.EmissionPoint),
            new XElement("secuencial", fiscal.Sequential),
            new XElement("fechaEmision", FormatDate(fiscal.IssueDate)),
            new XElement("autorizacion", fiscal.Authorization),
            Money("baseNoGraIva", fiscal.NotSubjectBase),
            Money("baseImponible", fiscal.ZeroRateBase),
            Money("baseImpGrav", fiscal.TaxedBase),
            Money("baseImpExe", fiscal.ExemptBase),
            Money("montoIce", fiscal.Ice),
            Money("montoIva", fiscal.Vat),
            Money("valRetBien10", taxes["9"].Sum(row => row.Amount)),
            Money("valRetServ20", taxes["10"].Sum(row => row.Amount)),
            Money("valorRetBienes", taxes["1"].Sum(row => row.Amount)),
            Money("valRetServ50", taxes["11"].Sum(row => row.Amount)),
            Money("valorRetServicios", taxes["2"].Sum(row => row.Amount)),
            Money("valRetServ100", taxes["3"].Sum(row => row.Amount)),
            reimbursementBase,
            new XElement("pagoExterior", new XElement("pagoLocExt", "01"),
                new XElement("paisEfecPago", "NA"), new XElement("aplicConvDobTrib", "NA"), new XElement("pagExtSujRetNorLeg", "NA")),
            paymentElement,
            air is null ? null : new XElement("air", air.Lines.Select(line => new XElement("detalleAir",
                new XElement("codRetAir", line.Code), Money("baseImpAir", line.Basis),
                Money("porcentajeAir", line.Rate), Money("valRetAir", line.Amount)))));
        if (header is not null)
        {
            element.Add(new XElement("estabRetencion1", header.Establishment), new XElement("ptoEmiRetencion1", header.EmissionPoint),
                new XElement("secRetencion1", header.Sequential), new XElement("autRetencion1", header.Authorization),
                new XElement("fechaEmiRet1", FormatDate(header.Date)));
        }

        return (new AtsXmlDetail(element, new AtsXmlDocumentOrigin("purchase", id)), null);
    }

    private sealed record WithholdingHeader(DateOnly Date, string Establishment, string EmissionPoint, string Sequential, string Authorization);

    private static (AtsXmlDetail?, AtsIssue) Block(string code, string message) => (null, new AtsIssue(code, "error", message));

    private static string FormatDate(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static XElement Money(string name, decimal amount) => new(name, amount.ToString("0.00", CultureInfo.InvariantCulture));
}
