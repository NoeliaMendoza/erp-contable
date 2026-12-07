using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Reporting;

public sealed record AtsPreviewIssue(string Code, string Severity, string Message)
{
    public string SeverityLabel => Severity == "warning" ? "Advertencia" : "Error";
}

public sealed record AtsPreviewDocument(string Kind, Guid DocumentId, string? Number, DateOnly Date, decimal Total,
    decimal? Tax, IReadOnlyList<AtsPreviewIssue> Issues, string? CounterpartyAtsCode = null,
    decimal? IncomeTaxWithheld = null, decimal? VatWithheld = null, Guid? OriginDocumentId = null)
{
    public string KindLabel => Kind switch
    {
        "purchase" => "Compra",
        "sale" => "Venta",
        "saleReturn" => "Devolución de venta",
        "saleCancellation" => "Anulación de venta",
        "purchaseCorrection" => "Corrección de compra",
        "saleWithholding" => "Retención recibida en venta",
        _ => Kind,
    };

    public string Reference => Number ?? DocumentId.ToString("D");
    public bool HasReportedTotal => Kind is not ("saleCancellation" or "purchaseCorrection");
    public bool HasOrigin => OriginDocumentId.HasValue;
    public string TotalLabel => Kind switch
    {
        "purchase" => "Costo registrado",
        "saleWithholding" => "Total retenido",
        _ => "Total registrado",
    };
}

public sealed record AtsPreview(DateOnly From, DateOnly Through, bool CanExport, IReadOnlyList<AtsPreviewIssue> Issues,
    IReadOnlyList<AtsPreviewDocument> Documents)
{
    public string PeriodLabel => FormattableString.Invariant($"{From:dd/MM/yyyy} al {Through:dd/MM/yyyy}");
    public bool HasExportBlock => !CanExport;
}

public sealed class AtsApi(ErpApiClient api)
{
    public Task<AtsPreview> PreviewAsync(int year, int month, bool periodReviewed = false) =>
        api.GetAsync<AtsPreview>(FormattableString.Invariant($"api/v1/reporting/ats/preview?year={year}&month={month}")
            + (periodReviewed ? "&periodReviewed=true" : ""));

    public Task<byte[]> ExportAsync(int year, int month) =>
        api.PostForBytesAsync("api/v1/reporting/ats/export", new { Year = year, Month = month, PeriodReviewed = true });
}
