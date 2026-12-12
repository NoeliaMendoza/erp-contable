using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

public enum StatementRowKind
{
    Section,
    Group,
    Line,
    Result,
    GroupTotal,
    SectionTotal,
    GrandTotal,
}

/// <summary>
/// Fila del balance general tal como se imprime: secciones, grupos del plan de cuentas
/// (por ejemplo «Activo corriente»), cuentas con su valor parcial, subtotales del grupo y totales.
/// </summary>
public sealed record StatementRow(
    StatementRowKind Kind,
    string Code,
    string Name,
    decimal? Partial = null,
    decimal? Subtotal = null,
    decimal? Total = null,
    FinancialStatementLineItem? Line = null,
    bool Indented = false)
{
    public bool IsHeading => Kind is StatementRowKind.Section or StatementRowKind.Group;

    public bool IsSection => Kind is StatementRowKind.Section or StatementRowKind.SectionTotal or StatementRowKind.GrandTotal;

    public bool IsGroup => Kind is StatementRowKind.Group or StatementRowKind.GroupTotal;

    public bool HasLedger => Line is not null;

    public bool IsGroupTotal => Kind == StatementRowKind.GroupTotal;

    public bool IsSectionTotal => Kind == StatementRowKind.SectionTotal;

    public bool IsIndentedLine => Indented && Kind is StatementRowKind.Line or StatementRowKind.GroupTotal;

    public bool HasSubtotal => Subtotal is not null;

    public bool HasTotal => Total is not null;

    /// <summary>Doble línea bajo el total del activo y el de pasivo más patrimonio.</summary>
    public bool IsDoubleRuled => Kind == StatementRowKind.GrandTotal;

    public string PartialLabel => Format(Partial);

    public string SubtotalLabel => Format(Subtotal);

    public string TotalLabel => Format(Total);

    private static string Format(decimal? value) =>
        value is { } amount ? amount.ToString("N2", CultureInfo.CurrentCulture) : string.Empty;
}

/// <summary>Arma las filas del balance general y del estado de resultados agrupando cada cuenta bajo su grupo de segundo nivel del plan.</summary>
public static class StatementLayout
{
    private const string OtherAccounts = "Otras cuentas";

    public static IReadOnlyList<StatementRow> BalanceSheet(
        BalanceSheetItem statement, IReadOnlyDictionary<Guid, AccountItem>? chart = null)
    {
        var rows = new List<StatementRow>();
        Section(rows, "ACTIVO", "activo", statement.AssetLines, chart, [], statement.TotalAssets, "TOTAL ACTIVO", grand: true);
        Section(rows, "PASIVO", "pasivo", statement.LiabilityLines, chart, [], statement.TotalLiabilities, "TOTAL PASIVO", grand: false);

        var results = new List<StatementRow>();
        if (statement.PriorPeriodsNetResult != 0m)
        {
            results.Add(new(StatementRowKind.Result, string.Empty, BalanceSheetText.PriorResults, Partial: statement.PriorPeriodsNetResult));
        }

        results.Add(new(StatementRowKind.Result, string.Empty, BalanceSheetText.CurrentResult(statement.CurrentPeriodNetResult),
            Partial: statement.CurrentPeriodNetResult));
        Section(rows, "PATRIMONIO", "patrimonio", statement.EquityLines, chart, results, statement.TotalEquity, "TOTAL PATRIMONIO", grand: false);

        rows.Add(new(StatementRowKind.GrandTotal, string.Empty, "TOTAL PASIVO Y PATRIMONIO", Total: statement.TotalLiabilitiesAndEquity));
        return rows;
    }

    public static IReadOnlyList<StatementRow> IncomeStatement(
        IncomeStatementItem statement, IReadOnlyDictionary<Guid, AccountItem>? chart = null)
    {
        var rows = new List<StatementRow>();
        Section(rows, "INGRESOS", "ingresos", statement.IncomeLines, chart, [], statement.TotalIncome, "TOTAL INGRESOS", grand: false);
        Section(rows, "COSTOS Y GASTOS", "costos y gastos", statement.ExpenseLines, chart, [], statement.TotalExpenses,
            "TOTAL COSTOS Y GASTOS", grand: false);
        rows.Add(new(StatementRowKind.GrandTotal, string.Empty, ResultTitle(statement), Total: statement.NetIncome));
        return rows;
    }

    public static string ResultTitle(IncomeStatementItem statement) =>
        statement.IsLoss ? "PÉRDIDA DEL EJERCICIO" : statement.IsProfit ? "UTILIDAD DEL EJERCICIO" : "RESULTADO DEL EJERCICIO";

    /// <summary>
    /// Plan de cuentas para agrupar los estados financieros. Si no se puede leer, el estado se muestra sin grupos:
    /// los saldos siguen siendo correctos, solo cambia la presentación.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, AccountItem>?> LoadChartAsync(AccountingApi? chartApi)
    {
        if (chartApi is null)
        {
            return null;
        }

        try
        {
            var accounts = new Dictionary<Guid, AccountItem>();
            PagedResult<AccountItem> page;
            var number = 1;
            do
            {
                page = await chartApi.ListAsync(number++, 100, null, null);
                foreach (var account in page.Items)
                {
                    accounts[account.Id] = account;
                }
            }
            while (page.Items.Count > 0 && number <= page.TotalPages);

            return accounts;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>Indica si el plan de cuentas permite separar alguna sección en grupos.</summary>
    public static bool HasGroups(IReadOnlyList<StatementRow> rows) => rows.Any(r => r.Kind == StatementRowKind.Group);

    private static void Section(
        List<StatementRow> rows,
        string title,
        string noun,
        IReadOnlyList<FinancialStatementLineItem> lines,
        IReadOnlyDictionary<Guid, AccountItem>? chart,
        List<StatementRow> results,
        decimal total,
        string totalTitle,
        bool grand)
    {
        rows.Add(new(StatementRowKind.Section, string.Empty, title));
        var groups = lines
            .GroupBy(line => GroupOf(line.AccountId, chart))
            .ToList();

        if (groups.All(g => g.Key is null))
        {
            rows.AddRange(lines.Select(Line));
            rows.AddRange(results);
            rows.Add(new(grand ? StatementRowKind.GrandTotal : StatementRowKind.SectionTotal, string.Empty, totalTitle, Total: total));
            return;
        }

        // Los grupos del plan van en orden de código; las cuentas sin grupo, al final.
        foreach (var group in groups.OrderBy(g => g.Key is null).ThenBy(g => g.Key?.Code, AccountCodeComparer.Instance))
        {
            var name = group.Key?.Name ?? OtherAccounts;
            rows.Add(new(StatementRowKind.Group, group.Key?.Code ?? string.Empty, name, Indented: true));
            rows.AddRange(group.Select(line => Line(line) with { Indented = true }));
            rows.Add(new(StatementRowKind.GroupTotal, string.Empty,
                group.Key is null ? $"Total otras cuentas de {noun}" : $"Total {name.ToLower(CultureInfo.CurrentCulture)}",
                Subtotal: group.Sum(line => line.Amount), Indented: true));
        }

        if (results.Count > 0)
        {
            rows.AddRange(results.Select(r => r with { Partial = null, Subtotal = r.Partial }));
        }

        rows.Add(new(grand ? StatementRowKind.GrandTotal : StatementRowKind.SectionTotal, string.Empty, totalTitle, Total: total));
    }

    private static StatementRow Line(FinancialStatementLineItem line) =>
        new(StatementRowKind.Line, line.Code, line.NameLabel, Partial: line.Amount, Line: line);

    /// <summary>
    /// Grupo de la cuenta: el antecesor que cuelga directamente de una cuenta raíz (Activo, Pasivo,
    /// Patrimonio). Las cuentas que no tienen ese antecesor quedan sin grupo.
    /// </summary>
    private static AccountItem? GroupOf(Guid accountId, IReadOnlyDictionary<Guid, AccountItem>? chart)
    {
        if (chart is null || !chart.TryGetValue(accountId, out var current))
        {
            return null;
        }

        var visited = new HashSet<Guid> { current.Id };
        var child = current;
        while (child.ParentId is { } parentId && chart.TryGetValue(parentId, out var parent))
        {
            if (parent.ParentId is null)
            {
                return ReferenceEquals(child, current) ? null : child;
            }

            if (!visited.Add(parent.Id))
            {
                return null;
            }

            child = parent;
        }

        return null;
    }
}
