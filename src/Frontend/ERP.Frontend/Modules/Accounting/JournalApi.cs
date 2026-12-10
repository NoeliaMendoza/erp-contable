using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

// Espejo del contrato HTTP del libro diario; no referencia la implementación del backend.

public sealed record JournalLineItem(
    int LineNumber, Guid AccountId, string AccountCode, string AccountName, decimal Debit, decimal Credit, string? Memo,
    Guid? CostCenterId = null, string? CostCenterCode = null, string? CostCenterName = null)
{
    public string CenterLabel => CostCenterId is null ? "Sin centro" : $"{CostCenterCode} - {CostCenterName}";
    public string Account => $"{AccountCode} - {AccountName}";

    public string DebitLabel => Amount(Debit);

    public string CreditLabel => Amount(Credit);

    public string MemoLabel => Memo ?? string.Empty;

    /// <summary>En el libro, las cuentas acreditadas van después de las debitadas y con sangría.</summary>
    public bool IsCredit => Credit > 0m && Debit == 0m;

    private static string Amount(decimal value) =>
        value == 0 ? string.Empty : value.ToString("N2", CultureInfo.CurrentCulture);
}

public sealed record JournalEntryItem(
    Guid Id, DateOnly AccountingDate, string Description, string Status,
    string SourceModule, string SourceDocumentType, Guid SourceDocumentId, DateTimeOffset PostedAtUtc,
    decimal TotalDebit, decimal TotalCredit, IReadOnlyList<JournalLineItem> Lines)
{
    public string DateLabel => AccountingDate.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture);

    public string SourceLabel => $"{SourceModule} · {SourceDocumentType}";

    public string TotalLabel => TotalDebit.ToString("N2", CultureInfo.CurrentCulture);

    public string TotalCreditLabel => TotalCredit.ToString("N2", CultureInfo.CurrentCulture);

    /// <summary>Orden contable de la partida: primero los cargos (Debe) y luego los abonos (Haber).</summary>
    public IReadOnlyList<JournalLineItem> BookLines =>
        Lines.OrderBy(l => l.IsCredit).ThenBy(l => l.LineNumber).ToList();

    public bool IsPosted => Status == "Posted";

    public bool IsReversed => Status == "Reversed";

    /// <summary>Origen legible: «Ventas, venta», «Contabilidad, asiento manual».</summary>
    public string OriginLabel => JournalSourceText.Describe(SourceModule, SourceDocumentType);

    public string StatusLabel => Status switch
    {
        "Posted" => "Contabilizado",
        "Reversed" => "Reversado",
        "Draft" => "Borrador",
        _ => Status,
    };
}

internal static class JournalSourceText
{
    public static string Describe(string module, string documentType)
    {
        var moduleName = module switch
        {
            "sales" => "Ventas",
            "purchases" => "Compras",
            "accounting" => "Contabilidad",
            "inventory" => "Inventario",
            "treasury" => "Tesorería",
            "production" => "Producción",
            _ => module,
        };
        var document = documentType switch
        {
            "manual" => "asiento manual",
            "sale" => "venta",
            "invoice" => "factura",
            "receipt" => "recepción de compra",
            "payment" => "pago",
            "collection" => "cobro",
            "adjustment" => "ajuste de inventario",
            "stock-return" => "devolución",
            "partial-reversal" => "corrección parcial",
            "reversal" => "reverso",
            "fixed-asset-depreciation" => "depreciación de activos",
            "fixed-asset-disposal" => "baja de activo",
            "consumption" => "consumo",
            _ => documentType,
        };
        return $"{moduleName}, {document}";
    }
}

public sealed class JournalApi(ErpApiClient api)
{
    public Task<PagedResult<JournalEntryItem>> ListAsync(
        int page, int pageSize, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var query = $"page={page}&pageSize={pageSize}";
        if (from is { } since)
        {
            query += "&from=" + since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (to is { } until)
        {
            query += "&to=" + until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return api.GetAsync<PagedResult<JournalEntryItem>>("api/v1/journal-entries?" + query, ct);
    }

    public Task<JournalEntryItem> GetAsync(Guid id, CancellationToken ct = default) =>
        api.GetAsync<JournalEntryItem>($"api/v1/journal-entries/{id:D}", ct);
}
