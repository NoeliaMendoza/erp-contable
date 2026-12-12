using ERP.Frontend.Modules.Accounting;

namespace ERP.Frontend.Modules.Reporting;

/// <summary>Construye el resumen del mayor a partir del detalle contable recibido.</summary>
public static class LedgerReportCalculator
{
    public static IReadOnlyList<LedgerReportItem> FromEntries(IEnumerable<JournalEntryReportItem> entries) =>
        entries
            .SelectMany(entry => entry.Lines)
            .GroupBy(line => new { line.AccountCode, line.AccountName })
            .OrderBy(group => group.Key.AccountCode, AccountCodeComparer.Instance)
            .ThenBy(group => group.Key.AccountName, StringComparer.Ordinal)
            .Select(group => new LedgerReportItem(
                group.Key.AccountCode,
                group.Key.AccountName,
                group.Sum(line => line.Debit),
                group.Sum(line => line.Credit)))
            .ToList();
}
