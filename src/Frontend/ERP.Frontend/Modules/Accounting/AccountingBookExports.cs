using System.Globalization;
using ERP.Frontend.Modules.Reporting;

namespace ERP.Frontend.Modules.Accounting;

/// <summary>
/// Hojas de Excel del libro mayor, el balance de comprobación y el balance general con el mismo
/// formato que la pantalla: encabezado de la empresa, columnas del libro y sumas al pie.
/// </summary>
public static class AccountingBookExports
{
    private const string Currency = "Expresado en dólares de los Estados Unidos";

    public static string RangeText(DateOnly from, DateOnly to) =>
        $"Del {from.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)} al {to.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)}";

    public static string CutOffText(DateOnly asOf) =>
        "Al " + asOf.ToString("d 'de' MMMM 'de' yyyy", AccountingClock.EcuadorCulture);

    public static ReportingExportFile GeneralLedger(
        string? company, GeneralLedgerItem ledger, IReadOnlyList<GeneralLedgerMovementItem> movements)
    {
        var rows = Heading(company, "LIBRO MAYOR", RangeText(ledger.From, ledger.To));
        rows.Add(["Cuenta:", ledger.Name]);
        rows.Add(["Código:", ledger.Code, null, null, ledger.NatureLabel]);
        rows.Add(["Fecha", "Detalle", "Debe USD", "Haber USD", "Saldo USD"]);
        rows.Add([ledger.From.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture), "Saldo anterior", null, null, ledger.OpeningBalance]);
        foreach (var movement in movements)
        {
            rows.Add(
            [
                movement.DateLabel,
                movement.DetailText,
                movement.Debit == 0m ? null : movement.Debit,
                movement.Credit == 0m ? null : movement.Credit,
                movement.RunningBalance,
            ]);
        }

        rows.Add([null, "SUMA", ledger.PeriodDebit, ledger.PeriodCredit, ledger.ClosingBalance]);
        return ExcelReportWriter.CreateSheet(
            $"libro-mayor-{Safe(ledger.Code)}-{ledger.From:yyyyMMdd}-{ledger.To:yyyyMMdd}.xlsx", "Libro mayor", rows);
    }

    public static ReportingExportFile TrialBalance(string? company, TrialBalanceItem report)
    {
        var rows = Heading(company, "BALANCE DE COMPROBACIÓN DE SUMAS Y SALDOS", RangeText(report.From, report.To));
        rows.Add([null, null, "SUMAS", null, "SALDOS"]);
        rows.Add(["Código", "Cuentas", "Debe USD", "Haber USD", "Deudor USD", "Acreedor USD"]);
        foreach (var line in report.Items)
        {
            rows.Add(
            [
                line.Code, line.Name,
                Blank(line.ClosingDebit), Blank(line.ClosingCredit),
                Blank(line.ClosingDebtorBalance), Blank(line.ClosingCreditorBalance),
            ]);
        }

        var totals = report.Totals;
        rows.Add([null, "SUMAS", totals.ClosingDebit, totals.ClosingCredit, totals.ClosingDebtorBalance, totals.ClosingCreditorBalance]);
        return ExcelReportWriter.CreateSheet(
            $"balance-de-comprobacion-{report.From:yyyyMMdd}-{report.To:yyyyMMdd}.xlsx", "Balance de comprobación", rows);
    }

    public static ReportingExportFile BalanceSheet(
        string? company, BalanceSheetItem statement, IEnumerable<StatementRow> layout, bool grouped) =>
        Statement(company, "BALANCE GENERAL", CutOffText(statement.AsOfDate), layout, grouped,
            $"balance-general-{statement.AsOfDate:yyyyMMdd}.xlsx", "Balance general");

    public static ReportingExportFile IncomeStatement(
        string? company, IncomeStatementItem statement, IEnumerable<StatementRow> layout, bool grouped) =>
        Statement(company, "ESTADO DE RESULTADOS", RangeText(statement.From, statement.To), layout, grouped,
            $"estado-de-resultados-{statement.From:yyyyMMdd}-{statement.To:yyyyMMdd}.xlsx", "Estado de resultados");

    private static ReportingExportFile Statement(
        string? company, string title, string period, IEnumerable<StatementRow> layout, bool grouped, string fileName, string sheetName)
    {
        var rows = Heading(company, title, period);
        rows.Add(grouped
            ? ["Código", "Cuenta", "Parcial USD", "Subtotal USD", "Total USD"]
            : ["Código", "Cuenta", "Parcial USD", "Total USD"]);
        foreach (var row in layout)
        {
            var name = row.Indented && row.Kind == StatementRowKind.Line ? "    " + row.Name : row.Name;
            rows.Add(grouped
                ? [row.Code, name, row.Partial, row.Subtotal, row.Total]
                : [row.Code, name, row.Partial, row.Total]);
            if (row.Kind is StatementRowKind.SectionTotal or StatementRowKind.GrandTotal)
            {
                rows.Add([]);
            }
        }

        rows.Add([]);
        rows.Add([null, "GERENTE", null, "CONTADOR"]);
        return ExcelReportWriter.CreateSheet(fileName, sheetName, rows);
    }

    private static List<IReadOnlyList<object?>> Heading(string? company, string title, string period)
    {
        var rows = new List<IReadOnlyList<object?>>();
        if (!string.IsNullOrWhiteSpace(company))
        {
            rows.Add([company.ToUpper(AccountingClock.EcuadorCulture)]);
        }

        rows.Add([title]);
        rows.Add([period]);
        rows.Add([Currency]);
        rows.Add([]);
        return rows;
    }

    private static decimal? Blank(decimal value) => value == 0m ? null : value;

    private static string Safe(string code) =>
        new(code.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
}

/// <summary>Textos del patrimonio compartidos por la pantalla y la hoja de Excel.</summary>
public static class BalanceSheetText
{
    public const string PriorResults = "Resultados acumulados de ejercicios anteriores";

    public static string CurrentResult(decimal amount) => amount < 0m ? "Pérdida del ejercicio" : "Utilidad del ejercicio";
}
