using ERP.BuildingBlocks.Domain;
using ERP.Tributario.Sri;

namespace ERP.Modules.Reporting.Services;

public sealed record AtsPreviewResponse(DateOnly From, DateOnly Through, bool CanExport,
    IReadOnlyList<AtsIssue> Issues, IReadOnlyList<AtsSourceDocument> Documents);

public sealed class AtsPreviewService(IEnumerable<IAtsDocumentSource> sources)
{
    public async Task<AtsPreviewResponse> GetAsync(int year, int month, CancellationToken ct)
    {
        if (year is < 1 or > 9999 || month is < 1 or > 12)
            throw new DomainException("ats_period_invalid", "Indique un año y un mes válidos.");

        var from = new DateOnly(year, month, 1);
        var through = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var documents = new List<AtsSourceDocument>();
        foreach (var source in sources)
            documents.AddRange(await source.ListAsync(from, through, ct));

        var salesSection = AtsSalesXmlSection.Build(documents);
        var ordered = documents.Select(row => salesSection.Issues.TryGetValue(row.DocumentId, out var issue)
                ? row with { Issues = [.. row.Issues, issue] }
                : row)
            .OrderBy(row => row.Date).ThenBy(row => row.Kind, StringComparer.Ordinal)
            .ThenBy(row => row.DocumentId).ToArray();
        var issues = new List<AtsIssue>
        {
            new("ats_withholding_source_unavailable", "error", "Falta completar las fuentes de retenciones del período. Se muestran las retenciones registradas en Compras y Ventas."),
            new("ats_catalog_rules_pending", "error", "Falta completar las reglas del catálogo ATS para comprobantes, sustento, formas de pago y retenciones."),
        };
        if (ordered.Length == 0)
            issues.Add(new("ats_period_empty", "warning", "No se encontraron compras, ventas ni retenciones en este período."));

        return new AtsPreviewResponse(from, through, CanExport: false, issues, ordered);
    }
}
