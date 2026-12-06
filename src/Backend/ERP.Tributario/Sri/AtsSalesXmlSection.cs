using System.Globalization;
using System.Xml.Linq;

namespace ERP.Tributario.Sri;

public sealed record AtsSalesXmlResult(IReadOnlyList<AtsXmlDetail> Details, IReadOnlyDictionary<Guid, AtsIssue> Issues);

public static class AtsSalesXmlSection
{
    // Tabla 4 del ATS: documentos autorizados en ventas, excepto notas de crédito y débito.
    private const string AuthorizedSalesDocumentCode = "18";

    public static AtsSalesXmlResult Build(IReadOnlyList<AtsSourceDocument> documents)
    {
        var issues = new Dictionary<Guid, AtsIssue>();
        var sales = new Dictionary<Guid, (AtsSourceDocument Source, AtsSaleFiscalData Fiscal)>();
        foreach (var sale in documents.Where(row => row.Kind == "sale" && !HasErrors(row)))
        {
            if (sale.SaleFiscalData is not { DocumentType: "01", EmissionType: "F" } fiscal ||
                sale.CounterpartyAtsCode is not ("04" or "05") || string.IsNullOrWhiteSpace(fiscal.CustomerNumber))
            {
                issues.Add(sale.DocumentId, new("ats_sale_xml_unsupported", "error",
                    "La generación inicial admite facturas físicas con RUC o cédula del cliente."));
                continue;
            }

            sales.Add(sale.DocumentId, (sale, fiscal));
        }

        var withholdings = documents.Where(row => row.Kind == "saleWithholding" && !HasErrors(row)).ToArray();
        foreach (var withholding in withholdings)
        {
            if (withholding.OriginDocumentId is not { } id || !sales.ContainsKey(id))
            {
                issues.Add(withholding.DocumentId, new("ats_sale_withholding_group_unavailable", "error",
                    "Falta determinar cómo declarar esta retención sin una factura elegible del mismo período."));
            }
        }

        var withholdingsBySale = withholdings.ToLookup(row => row.OriginDocumentId);
        var details = new List<AtsXmlDetail>();
        foreach (var group in sales.Values.GroupBy(row => (row.Source.CounterpartyAtsCode, row.Fiscal.CustomerNumber,
            row.Fiscal.DocumentType, row.Fiscal.EmissionType)))
        {
            var relatedParty = group.First().Fiscal.RelatedParty;
            if (group.Any(row => row.Fiscal.RelatedParty != relatedParty))
            {
                foreach (var row in group)
                    issues.Add(row.Source.DocumentId, new("ats_sale_related_party_conflict", "error",
                        "Los comprobantes del cliente tienen valores distintos para parte relacionada."));
                continue;
            }

            var linked = group.SelectMany(row => withholdingsBySale[row.Source.DocumentId]).ToArray();
            var methods = group.SelectMany(row => row.Fiscal.PaymentMethods).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var detail = new XElement("detalleVentas",
                new XElement("tpIdCliente", group.Key.CounterpartyAtsCode),
                new XElement("idCliente", group.Key.CustomerNumber),
                new XElement("parteRelVtas", relatedParty ? "SI" : "NO"),
                new XElement("tipoComprobante", AuthorizedSalesDocumentCode),
                new XElement("tipoEmision", group.Key.EmissionType),
                new XElement("numeroComprobantes", group.Count()),
                Money("baseNoGraIva", group.Sum(row => row.Fiscal.NotSubjectBase)),
                Money("baseImponible", group.Sum(row => row.Fiscal.ZeroRateBase)),
                Money("baseImpGrav", group.Sum(row => row.Fiscal.TaxedBase)),
                Money("montoIva", group.Sum(row => row.Fiscal.Vat)),
                Money("valorRetIva", linked.Sum(row => row.VatWithheld ?? 0m)),
                Money("valorRetRenta", linked.Sum(row => row.IncomeTaxWithheld ?? 0m)),
                new XElement("formasDePago", methods.Select(code => new XElement("formaPago", code))));
            details.Add(new AtsXmlDetail(detail)
            {
                RelatedOrigins = group.Select(row => Origin(row.Source)).Concat(linked.Select(Origin)).ToArray(),
            });
        }

        return new AtsSalesXmlResult(details, issues);
    }

    private static bool HasErrors(AtsSourceDocument row) => row.Issues.Any(issue => issue.Severity == "error");

    private static AtsXmlDocumentOrigin Origin(AtsSourceDocument row) => new(row.Kind, row.DocumentId);

    private static XElement Money(string name, decimal amount) => new(name, amount.ToString("0.00", CultureInfo.InvariantCulture));
}
