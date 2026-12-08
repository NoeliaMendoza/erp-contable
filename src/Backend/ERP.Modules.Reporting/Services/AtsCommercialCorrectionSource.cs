using ERP.Modules.Accounting.Contracts;
using ERP.Tributario.Sri;

namespace ERP.Modules.Reporting.Services;

internal sealed class AtsCommercialCorrectionSource(ICommercialCorrectionQuery corrections) : IAtsDocumentSource
{
    public async Task<IReadOnlyList<AtsSourceDocument>> ListAsync(DateOnly from, DateOnly through, CancellationToken ct)
    {
        var rows = await corrections.ListAsync(from, through, ct);
        return rows.Select(row => new AtsSourceDocument(
            row.SourceModule == "purchases" ? "purchaseCorrection" : "saleCancellation",
            row.JournalId, null, row.Date, 0m, null,
            [new("ats_correction_fiscal_support_missing", "error",
                "La corrección contabilizada requiere su respaldo fiscal para clasificarla en el ATS.")],
            OriginDocumentId: row.DocumentId)).ToArray();
    }
}
