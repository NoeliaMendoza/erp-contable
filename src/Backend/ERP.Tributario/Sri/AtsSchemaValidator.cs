using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace ERP.Tributario.Sri;

public sealed record AtsSchemaIssue(string Message, int? Line, int? Column);

public static class AtsSchemaValidator
{
    private const string ResourceName = "ERP.Tributario.Sri.ats.xsd";
    private static readonly Lazy<XmlSchemaSet> Schema = new(LoadSchema);

    public static IReadOnlyList<AtsSchemaIssue> Validate(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<AtsSchemaIssue>();
        document.Validate(Schema.Value, (sender, args) =>
        {
            var location = sender as IXmlLineInfo;
            var hasLocation = location?.HasLineInfo() == true;
            issues.Add(new AtsSchemaIssue(args.Message, hasLocation ? location!.LineNumber : null,
                hasLocation ? location!.LinePosition : null));
        });
        return issues;
    }

    private static XmlSchemaSet LoadSchema()
    {
        using var stream = typeof(AtsSchemaValidator).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("No se encontró el XSD oficial del ATS.");
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var schemas = new XmlSchemaSet { XmlResolver = null };
        schemas.Add(null, reader);
        schemas.Compile();
        return schemas;
    }
}
