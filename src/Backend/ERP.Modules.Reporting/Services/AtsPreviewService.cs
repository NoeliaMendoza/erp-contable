using System.Globalization;
using System.Security.Cryptography;
using ERP.BuildingBlocks.Domain;
using ERP.Modules.Platform.Contracts;
using ERP.Tributario.Sri;

namespace ERP.Modules.Reporting.Services;

public sealed record AtsPreviewResponse(DateOnly From, DateOnly Through, bool CanExport,
    IReadOnlyList<AtsIssue> Issues, IReadOnlyList<AtsSourceDocument> Documents);

public sealed record AtsExportFile(string Name, byte[] Content);

public sealed class AtsPreviewService(IEnumerable<IAtsDocumentSource> sources, IAtsInformantProvider informants, IAtsExportAudit audit)
{
    private const string NormativeVersion = "SRI ATS ficha 2025-02-07; catálogo 2026-08-06; XSD 2020-12-02";

    public async Task<AtsPreviewResponse> GetAsync(int year, int month, CancellationToken ct, bool periodReviewed = false) =>
        (await PrepareAsync(year, month, periodReviewed, ct)).Preview;

    public async Task<AtsExportFile> ExportAsync(int year, int month, bool periodReviewed, CancellationToken ct)
    {
        var (preview, content, ruc) = await PrepareAsync(year, month, periodReviewed, ct);
        if (content is null || ruc is null)
        {
            var issue = preview.Issues.Concat(preview.Documents.SelectMany(row => row.Issues))
                .FirstOrDefault(row => row.Severity == "error");
            throw new DomainException("ats_export_blocked", issue?.Message ?? "El período no tiene documentos para exportar.");
        }

        await audit.RecordAsync(preview.From, ruc, NormativeVersion, Convert.ToHexString(SHA256.HashData(content)), ct);
        return new AtsExportFile($"ats-{preview.From.ToString("yyyy-MM", CultureInfo.InvariantCulture)}.xml", content);
    }

    private async Task<(AtsPreviewResponse Preview, byte[]? Content, string? Ruc)> PrepareAsync(
        int year, int month, bool periodReviewed, CancellationToken ct)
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
        var issues = new List<AtsIssue>();
        if (!periodReviewed)
            issues.Add(new("ats_withholding_source_unavailable", "error", "Coteje los comprobantes y retenciones del período y confirme la revisión."));
        if (ordered.Length == 0)
            issues.Add(new("ats_period_empty", "warning", "No se encontraron compras, ventas ni retenciones en este período."));

        var candidates = await informants.ListAsync(ct);
        var informant = candidates.Count == 1 && candidates[0].ValidFrom <= through ? candidates[0] : null;
        if (informant is null)
            issues.Add(new("ats_informant_ambiguous", "error", "Configure un único contribuyente declarante vigente para atribuir los documentos de la empresa."));
        else if (informant.ActiveEstablishments.Count == 0)
            issues.Add(new("ats_establishments_missing", "error", "El declarante requiere establecimientos activos registrados."));

        var salesByEstablishment = new Dictionary<string, decimal>(StringComparer.Ordinal);
        for (var i = 0; i < ordered.Length; i++)
        {
            var row = ordered[i];
            if (row.Kind == "sale" && row.SaleFiscalData is { } fiscal && informant is not null)
            {
                if (!informant.ActiveEstablishments.Contains(fiscal.Establishment, StringComparer.Ordinal))
                {
                    ordered[i] = row with { Issues = [.. row.Issues, new("ats_sale_establishment_unknown", "error", "El establecimiento de la factura no está activo para el declarante.")] };
                    continue;
                }

                salesByEstablishment[fiscal.Establishment] = salesByEstablishment.GetValueOrDefault(fiscal.Establishment)
                    + fiscal.NotSubjectBase + fiscal.ZeroRateBase + fiscal.TaxedBase;
            }
        }

        byte[]? content = null;
        if (informant is not null && ordered.Length > 0 && !issues.Any(IsError) && !ordered.SelectMany(row => row.Issues).Any(IsError))
        {
            var purchases = ordered.Where(row => row.Kind == "purchase").Select(row => row.PurchaseXmlDetail).ToArray();
            if (purchases.Any(detail => detail is null) || ordered.Any(row => row.Kind is not ("sale" or "purchase" or "saleWithholding")))
                issues.Add(new("ats_source_xml_missing", "error", "El período contiene documentos sin una regla de exportación."));
            else
            {
                var generated = AtsXmlGenerator.Generate(new AtsXmlPeriod(new(informant.Ruc, informant.LegalName), from,
                    salesByEstablishment.Values.Sum(), informant.ActiveEstablishments
                        .Select(code => new AtsEstablishmentSales(code, salesByEstablishment.GetValueOrDefault(code))).ToArray(),
                    purchases.OfType<AtsXmlDetail>().ToArray(), salesSection.Details));
                content = generated.Content;
                foreach (var schemaIssue in generated.Issues)
                {
                    var issue = new AtsIssue("ats_schema_invalid", "error", $"{schemaIssue.ElementPath} · {schemaIssue.Message}");
                    var index = schemaIssue.Origin is { } origin
                        ? Array.FindIndex(ordered, row => row.DocumentId == origin.DocumentId && row.Kind == origin.Kind)
                        : -1;
                    if (index >= 0)
                        ordered[index] = ordered[index] with { Issues = [.. ordered[index].Issues, issue] };
                    else
                        issues.Add(issue);
                }
            }
        }

        return (new AtsPreviewResponse(from, through, content is not null, issues, ordered), content, informant?.Ruc);
    }

    private static bool IsError(AtsIssue issue) => issue.Severity == "error";
}
