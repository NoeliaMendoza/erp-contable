using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace ERP.Tributario.Sri;

/// <summary>Identifica el documento del ERP que dio origen a un elemento XML sin modificar el archivo.</summary>
public sealed record AtsXmlDocumentOrigin(string Kind, Guid DocumentId);

public sealed record AtsSchemaIssue(string Message, int? Line, int? Column, string? ElementPath, AtsXmlDocumentOrigin? Origin);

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
            var element = sender as XElement ?? (sender as XAttribute)?.Parent;
            var ancestors = element?.AncestorsAndSelf().ToArray() ?? [];
            var path = ancestors.Length == 0
                ? null
                : "/" + string.Join('/', ancestors.Reverse().Select(node => node.Name.LocalName));
            var origins = ancestors.SelectMany(node => node.Annotations<AtsXmlDocumentOrigin>()).Distinct().ToArray();
            foreach (var origin in origins.Cast<AtsXmlDocumentOrigin?>().DefaultIfEmpty())
            {
                issues.Add(new AtsSchemaIssue(args.Message, hasLocation ? location!.LineNumber : null,
                    hasLocation ? location!.LinePosition : null, path, origin));
            }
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
