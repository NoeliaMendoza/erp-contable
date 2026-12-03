using System.Globalization;
using System.Reflection;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace ERP.Tributario.Sri;

public sealed record SriInvoiceLine(
    string ProductCode,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal Discount,
    string VatPercentageCode,
    decimal VatRate,
    decimal VatAmount);

/// <summary>Data needed to render the SRI invoice schema. All issuer fields must come from the server-side taxpayer profile.</summary>
public sealed record SriInvoiceXmlData(
    string AccessKey,
    DateOnly IssueDate,
    string IssuerRuc,
    string IssuerLegalName,
    string? IssuerTradeName,
    string MatrixAddress,
    string? EstablishmentAddress,
    string EstablishmentCode,
    string EmissionPointCode,
    long Sequential,
    SriEnvironment Environment,
    string? SpecialTaxpayerResolution,
    bool KeepsAccounting,
    string CustomerIdentificationType,
    string CustomerIdentificationNumber,
    string CustomerName,
    string? CustomerAddress,
    string PaymentMethodCode,
    IReadOnlyList<SriInvoiceLine> Lines);

/// <summary>Builds and validates an unsigned invoice XML with the SRI-published 2.1.0 schema.</summary>
public sealed class SriInvoiceXmlBuilder : IElectronicDocumentXmlBuilder
{
    public const string Schema = "2.1.0";
    public const string SriXmlSchemaResource = "ERP.Tributario.Sri.factura_V2.1.0.xsd";
    public const string XmlSignatureSchemaResource = "ERP.Tributario.Sri.xmldsig-core-schema.xsd";

    public ElectronicDocumentType DocumentType => ElectronicDocumentType.Factura;
    public string SchemaVersion => Schema;

    public Task<string> BuildAsync(object document, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (document is not SriInvoiceXmlData data)
            throw new ArgumentException($"El documento debe ser {nameof(SriInvoiceXmlData)}.", nameof(document));
        return Task.FromResult(Build(data));
    }

    public static string Build(SriInvoiceXmlData data)
    {
        Validate(data);
        var ns = XNamespace.None;
        var subtotal = data.Lines.Sum(line => decimal.Round(line.Quantity * line.UnitPrice - line.Discount, 2));
        var totalDiscount = data.Lines.Sum(line => line.Discount);
        var vatTotal = data.Lines.Sum(line => line.VatAmount);
        var total = subtotal + vatTotal;
        var totalsByRate = data.Lines.GroupBy(line => (line.VatPercentageCode, line.VatRate))
            .OrderBy(group => group.Key.VatPercentageCode, StringComparer.Ordinal);

        var xml = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XElement(ns + "factura", new XAttribute("id", "comprobante"), new XAttribute("version", Schema),
                new XElement(ns + "infoTributaria",
                    Element("ambiente", ((int)data.Environment).ToString(CultureInfo.InvariantCulture)),
                    Element("tipoEmision", "1"),
                    Element("razonSocial", data.IssuerLegalName),
                    OptionalElement("nombreComercial", data.IssuerTradeName),
                    Element("ruc", data.IssuerRuc),
                    Element("claveAcceso", data.AccessKey),
                    Element("codDoc", "01"),
                    Element("estab", data.EstablishmentCode),
                    Element("ptoEmi", data.EmissionPointCode),
                    Element("secuencial", data.Sequential.ToString("D9", CultureInfo.InvariantCulture)),
                    Element("dirMatriz", data.MatrixAddress),
                    OptionalElement("contribuyenteEspecial", data.SpecialTaxpayerResolution)),
                new XElement(ns + "infoFactura",
                    Element("fechaEmision", data.IssueDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)),
                    OptionalElement("dirEstablecimiento", data.EstablishmentAddress),
                    Element("obligadoContabilidad", data.KeepsAccounting ? "SI" : "NO"),
                    Element("tipoIdentificacionComprador", data.CustomerIdentificationType),
                    Element("razonSocialComprador", data.CustomerName),
                    Element("identificacionComprador", data.CustomerIdentificationNumber),
                    OptionalElement("direccionComprador", data.CustomerAddress),
                    Element("totalSinImpuestos", Amount(subtotal)),
                    Element("totalDescuento", Amount(totalDiscount)),
                    new XElement(ns + "totalConImpuestos", totalsByRate.Select(group =>
                        new XElement(ns + "totalImpuesto",
                            Element("codigo", "2"),
                            Element("codigoPorcentaje", group.Key.VatPercentageCode),
                            Element("baseImponible", Amount(group.Sum(line => decimal.Round(line.Quantity * line.UnitPrice - line.Discount, 2)))),
                            Element("tarifa", Amount(group.Key.VatRate)),
                            Element("valor", Amount(group.Sum(line => line.VatAmount)))))),
                    Element("propina", Amount(0m)),
                    Element("importeTotal", Amount(total)),
                    Element("moneda", "DOLAR"),
                    new XElement(ns + "pagos", new XElement(ns + "pago",
                        Element("formaPago", data.PaymentMethodCode), Element("total", Amount(total))))),
                new XElement(ns + "detalles", data.Lines.Select(line =>
                    new XElement(ns + "detalle",
                        OptionalElement("codigoPrincipal", line.ProductCode),
                        Element("descripcion", line.Description),
                        Element("cantidad", Amount(line.Quantity)),
                        Element("precioUnitario", Amount(line.UnitPrice)),
                        Element("descuento", Amount(line.Discount)),
                        Element("precioTotalSinImpuesto", Amount(decimal.Round(line.Quantity * line.UnitPrice - line.Discount, 2))),
                        new XElement(ns + "impuestos", new XElement(ns + "impuesto",
                            Element("codigo", "2"),
                            Element("codigoPorcentaje", line.VatPercentageCode),
                            Element("tarifa", Amount(line.VatRate)),
                            Element("baseImponible", Amount(decimal.Round(line.Quantity * line.UnitPrice - line.Discount, 2))),
                            Element("valor", Amount(line.VatAmount)))))))));

        ValidateAgainstSriSchema(xml);
        return xml.ToString(SaveOptions.DisableFormatting);
    }

    public static void ValidateAgainstSriSchema(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var schemas = LoadSchemaSet();
        var errors = new List<string>();
        document.Validate(schemas, (_, args) => errors.Add(args.Message), addSchemaInfo: false);
        if (errors.Count > 0)
            throw new XmlSchemaValidationException(string.Join(" ", errors));
    }

    private static XmlSchemaSet LoadSchemaSet()
    {
        var assembly = typeof(SriInvoiceXmlBuilder).GetTypeInfo().Assembly;
        using var signatureSchema = assembly.GetManifestResourceStream(XmlSignatureSchemaResource)
            ?? throw new InvalidOperationException("No se encontró el esquema XML Signature requerido por el XSD del SRI.");
        using var sriSchema = assembly.GetManifestResourceStream(SriXmlSchemaResource)
            ?? throw new InvalidOperationException("No se encontró el XSD de factura SRI 2.1.0.");

        var readerSettings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null };
        var schemas = new XmlSchemaSet { XmlResolver = null };
        using (var signatureReader = XmlReader.Create(signatureSchema, readerSettings))
            schemas.Add("http://www.w3.org/2000/09/xmldsig#", signatureReader);
        using (var invoiceReader = XmlReader.Create(sriSchema, readerSettings))
            schemas.Add(null, invoiceReader);
        schemas.Compile();
        return schemas;
    }

    private static void Validate(SriInvoiceXmlData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Lines.Count == 0)
            throw new ArgumentException("La factura debe contener al menos un detalle.", nameof(data));
        if (data.Environment != SriEnvironment.Pruebas)
            throw new ArgumentException("La factura simulada solo admite el ambiente de pruebas.", nameof(data));
        if (data.IssuerRuc.Length != 13 || !DigitsOnly(data.IssuerRuc)
            || data.AccessKey.Length != 49 || !DigitsOnly(data.AccessKey))
            throw new ArgumentException("El RUC y la clave de acceso deben respetar el formato SRI.", nameof(data));
        if (data.Sequential is < 1 or > 999_999_999 || data.EstablishmentCode.Length != 3
            || data.EmissionPointCode.Length != 3 || !DigitsOnly(data.EstablishmentCode)
            || !DigitsOnly(data.EmissionPointCode))
            throw new ArgumentException("Serie y secuencial no respetan el formato SRI.", nameof(data));
    }

    private static XElement Element(string name, string value) => new(name, value);
    private static XElement? OptionalElement(string name, string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : new XElement(name, value.Trim());
    private static string Amount(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static bool DigitsOnly(string value) => value.All(char.IsAsciiDigit);
}
