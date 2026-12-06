using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ERP.Tributario.Sri;

public sealed record AtsXmlInformant(string Ruc, string LegalName);

public sealed record AtsXmlDetail(XElement Element, AtsXmlDocumentOrigin? Origin = null)
{
    public IReadOnlyList<AtsXmlDocumentOrigin> RelatedOrigins { get; init; } = [];
}

public sealed record AtsEstablishmentSales(string Code, decimal Total);

public sealed record AtsXmlPeriod(AtsXmlInformant Informant, DateOnly Month, decimal TotalSales,
    IReadOnlyList<AtsEstablishmentSales> Establishments, IReadOnlyList<AtsXmlDetail> Purchases,
    IReadOnlyList<AtsXmlDetail> Sales);

public sealed record AtsXmlGeneration(byte[]? Content, IReadOnlyList<AtsSchemaIssue> Issues);

public static class AtsXmlGenerator
{
    public static AtsXmlGeneration Generate(AtsXmlPeriod period)
    {
        if (!IsMoney(period.TotalSales))
            return Invalid("/iva/totalVentas", "Informe un total de ventas no negativo, con hasta dos decimales.");

        if (period.Establishments.Select(row => row.Code).Distinct(StringComparer.Ordinal).Count() != period.Establishments.Count)
            return Invalid("/iva/ventasEstablecimiento", "Cada establecimiento debe aparecer una sola vez.");

        if (period.Establishments.Any(row => row.Code.Length != 3 || !row.Code.All(char.IsAsciiDigit) || row.Code == "000"))
            return Invalid("/iva/ventasEstablecimiento", "Informe códigos de establecimiento de tres dígitos, entre 001 y 999.");

        if (period.Establishments.Any(row => !IsMoney(row.Total)) ||
            period.Establishments.Sum(row => row.Total) > period.TotalSales)
        {
            return Invalid("/iva/ventasEstablecimiento", "Revise los importes por establecimiento y el total de ventas.");
        }

        if (period.Establishments.Count == 0)
            return Invalid("/iva/numEstabRuc", "Informe los establecimientos activos del contribuyente.");

        if (period.Purchases.Count == 0 && period.Sales.Count == 0)
            return Invalid("/iva", "El período no tiene compras ni ventas para exportar.");

        var root = new XElement("iva",
            new XElement("TipoIDInformante", "R"),
            new XElement("IdInformante", period.Informant.Ruc),
            new XElement("razonSocial", period.Informant.LegalName.Replace(".", "", StringComparison.Ordinal).Trim()),
            new XElement("Anio", period.Month.ToString("yyyy", CultureInfo.InvariantCulture)),
            new XElement("Mes", period.Month.ToString("MM", CultureInfo.InvariantCulture)),
            new XElement("numEstabRuc", period.Establishments.Count.ToString("D3", CultureInfo.InvariantCulture)),
            new XElement("totalVentas", Money(period.TotalSales)),
            new XElement("codigoOperativo", "IVA"),
            Section("compras", period.Purchases),
            Section("ventas", period.Sales),
            new XElement("ventasEstablecimiento", period.Establishments.OrderBy(row => row.Code, StringComparer.Ordinal)
                .Select(row => new XElement("ventaEst",
                    new XElement("codEstab", row.Code),
                    new XElement("ventasEstab", Money(row.Total))))));
        var document = new XDocument(root);
        var issues = AtsSchemaValidator.Validate(document);
        if (issues.Count > 0)
            return new AtsXmlGeneration(null, issues);

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            NewLineChars = "\n",
        }))
        {
            document.Save(writer);
        }

        return new AtsXmlGeneration(stream.ToArray(), issues);
    }

    private static XElement? Section(string name, IReadOnlyList<AtsXmlDetail> details) =>
        details.Count == 0 ? null : new XElement(name, details.Select(detail =>
        {
            var copy = new XElement(detail.Element);
            if (detail.Origin is { } origin)
                copy.AddAnnotation(origin);
            foreach (var related in detail.RelatedOrigins)
                copy.AddAnnotation(related);
            return copy;
        }));

    private static AtsXmlGeneration Invalid(string path, string message) =>
        new(null, [new AtsSchemaIssue(message, null, null, path, null)]);

    private static bool IsMoney(decimal amount) =>
        amount is >= 0m and <= 999_999_999_999.99m && decimal.Round(amount, 2) == amount;

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}
