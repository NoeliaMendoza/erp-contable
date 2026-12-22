using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Reporting;

/// <summary>Espejo del contrato HTTP publicado por Contabilidad para el libro diario.</summary>
public sealed record JournalLineReportItem(
    int LineNumber,
    Guid AccountId,
    string AccountCode,
    string AccountName,
    decimal Debit,
    decimal Credit,
    string? Memo)
{
    public string AccountLabel => $"{AccountCode} - {AccountName}";

    public string DebitLabel => Debit == 0m ? string.Empty : Debit.ToString("N2", EcuadorCulture);

    public string CreditLabel => Credit == 0m ? string.Empty : Credit.ToString("N2", EcuadorCulture);

    public string MemoLabel => Memo ?? string.Empty;

    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");
}

/// <summary>Asiento contable de la empresa activa, incluido su detalle de debe y haber.</summary>
public sealed record JournalEntryReportItem(
    Guid Id,
    DateOnly AccountingDate,
    string Description,
    string Status,
    string SourceModule,
    string SourceDocumentType,
    Guid SourceDocumentId,
    DateTimeOffset PostedAtUtc,
    decimal TotalDebit,
    decimal TotalCredit,
    IReadOnlyList<JournalLineReportItem> Lines)
{
    public string DateLabel => AccountingDate.ToString("dd/MM/yyyy", EcuadorCulture);

    /// <summary>Origen del asiento en palabras del usuario, sin los códigos internos de los módulos.</summary>
    public string SourceLabel => JournalSourceLabels.Describe(SourceModule, SourceDocumentType);

    public string StatusLabel => Status switch
    {
        "Posted" => "Contabilizado",
        "Reversed" => "Reversado",
        "Draft" => "Borrador",
        _ => Status,
    };

    public string TotalLabel => $"USD {TotalDebit.ToString("N2", EcuadorCulture)}";

    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");
}

/// <summary>Traduce el módulo y el tipo de documento de origen de un asiento a un texto en español.</summary>
internal static class JournalSourceLabels
{
    private static readonly Dictionary<string, string> Modules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["accounting"] = "Contabilidad",
        ["sales"] = "Ventas",
        ["purchases"] = "Compras",
        ["inventory"] = "Inventario",
        ["payroll"] = "Nómina",
        ["production"] = "Producción",
    };

    private static readonly Dictionary<string, string> Documents = new(StringComparer.OrdinalIgnoreCase)
    {
        ["manual"] = "Asiento manual",
        ["opening"] = "Asiento de apertura",
        ["sale"] = "Venta",
        ["collection"] = "Cobro a cliente",
        ["receipt"] = "Recepción de compra",
        ["payment"] = "Pago a proveedor",
        ["adjustment"] = "Ajuste de inventario",
        ["payroll-run"] = "Rol de pagos",
        ["order"] = "Orden de producción",
        ["reversal"] = "Reverso",
        ["partial-reversal"] = "Reverso parcial",
    };

    public static string Describe(string? module, string? documentType)
    {
        var moduleLabel = module is not null && Modules.TryGetValue(module, out var m) ? m : null;
        var documentLabel = documentType is not null && Documents.TryGetValue(documentType, out var d) ? d : null;
        return (moduleLabel, documentLabel) switch
        {
            (not null, not null) => $"{documentLabel} de {moduleLabel}",
            (null, not null) => documentLabel,
            (not null, null) => $"Documento de {moduleLabel}",
            _ => "Documento de otro módulo",
        };
    }
}

/// <summary>Saldo agrupado por cuenta para el libro mayor del periodo seleccionado.</summary>
public sealed record LedgerReportItem(string AccountCode, string AccountName, decimal Debit, decimal Credit)
{
    public string AccountLabel => $"{AccountCode} - {AccountName}";

    public string DebitLabel => $"USD {Debit.ToString("N2", EcuadorCulture)}";

    public string CreditLabel => $"USD {Credit.ToString("N2", EcuadorCulture)}";

    public string BalanceLabel => $"USD {decimal.Abs(Debit - Credit).ToString("N2", EcuadorCulture)}";

    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");
}

/// <summary>Cliente de solo lectura del endpoint de asientos publicado por Contabilidad.</summary>
public sealed class JournalReportApi(ErpApiClient api)
{
    public Task<PagedResult<JournalEntryReportItem>> ListAsync(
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

        return api.GetAsync<PagedResult<JournalEntryReportItem>>("api/v1/journal-entries?" + query, ct);
    }

    /// <summary>
    /// Recorre las páginas publicadas por el servidor para construir un mayor completo del periodo.
    /// No aplica reglas contables: solo agrupa las líneas que devuelve Contabilidad.
    /// </summary>
    public async Task<IReadOnlyList<JournalEntryReportItem>> ListAllAsync(
        DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var entries = new List<JournalEntryReportItem>();
        var page = 1;

        while (true)
        {
            var result = await ListAsync(page, 100, from, to, ct);
            entries.AddRange(result.Items);
            var totalPages = result.PageSize == 0
                ? 1
                : (int)Math.Ceiling(result.TotalCount / (double)result.PageSize);
            if (page >= Math.Max(totalPages, 1) || result.Items.Count == 0)
            {
                return entries;
            }

            page++;
        }
    }
}
