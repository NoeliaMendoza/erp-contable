using System.Globalization;

namespace ERP.Frontend.Modules.Accounting;

public enum BalanceSheetRowKind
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
public sealed record BalanceSheetRow(
    BalanceSheetRowKind Kind,
    string Code,
    string Name,
    decimal? Partial = null,
    decimal? Subtotal = null,
    decimal? Total = null,
    FinancialStatementLineItem? Line = null,
    bool Indented = false)
{
    public bool IsHeading => Kind is BalanceSheetRowKind.Section or BalanceSheetRowKind.Group;

    public bool IsSection => Kind is BalanceSheetRowKind.Section or BalanceSheetRowKind.SectionTotal or BalanceSheetRowKind.GrandTotal;

    public bool IsGroup => Kind is BalanceSheetRowKind.Group or BalanceSheetRowKind.GroupTotal;

    public bool HasLedger => Line is not null;

    public bool IsGroupTotal => Kind == BalanceSheetRowKind.GroupTotal;

    public bool IsSectionTotal => Kind == BalanceSheetRowKind.SectionTotal;

    public bool IsIndentedLine => Indented && Kind is BalanceSheetRowKind.Line or BalanceSheetRowKind.GroupTotal;

    public bool HasSubtotal => Subtotal is not null;

    public bool HasTotal => Total is not null;

    /// <summary>Doble línea bajo el total del activo y el de pasivo más patrimonio.</summary>
    public bool IsDoubleRuled => Kind == BalanceSheetRowKind.GrandTotal;

    public string PartialLabel => Format(Partial);

    public string SubtotalLabel => Format(Subtotal);

    public string TotalLabel => Format(Total);

    private static string Format(decimal? value) =>
        value is { } amount ? amount.ToString("N2", CultureInfo.CurrentCulture) : string.Empty;
}

/// <summary>Arma las filas del balance general agrupando cada cuenta bajo su grupo de segundo nivel del plan.</summary>
public static class BalanceSheetLayout
{
    private const string OtherAccounts = "Otras cuentas";

    public static IReadOnlyList<BalanceSheetRow> Build(
        BalanceSheetItem statement, IReadOnlyDictionary<Guid, AccountItem>? chart = null)
    {
        var rows = new List<BalanceSheetRow>();
        Section(rows, "ACTIVO", "activo", statement.AssetLines, chart, [], statement.TotalAssets, "TOTAL ACTIVO", grand: true);
        Section(rows, "PASIVO", "pasivo", statement.LiabilityLines, chart, [], statement.TotalLiabilities, "TOTAL PASIVO", grand: false);

        var results = new List<BalanceSheetRow>();
        if (statement.PriorPeriodsNetResult != 0m)
        {
            results.Add(new(BalanceSheetRowKind.Result, string.Empty, BalanceSheetText.PriorResults, Partial: statement.PriorPeriodsNetResult));
        }

        results.Add(new(BalanceSheetRowKind.Result, string.Empty, BalanceSheetText.CurrentResult(statement.CurrentPeriodNetResult),
            Partial: statement.CurrentPeriodNetResult));
        Section(rows, "PATRIMONIO", "patrimonio", statement.EquityLines, chart, results, statement.TotalEquity, "TOTAL PATRIMONIO", grand: false);

        rows.Add(new(BalanceSheetRowKind.GrandTotal, string.Empty, "TOTAL PASIVO Y PATRIMONIO", Total: statement.TotalLiabilitiesAndEquity));
        return rows;
    }

    /// <summary>Indica si el plan de cuentas permite separar alguna sección en grupos.</summary>
    public static bool HasGroups(IReadOnlyList<BalanceSheetRow> rows) => rows.Any(r => r.Kind == BalanceSheetRowKind.Group);

    private static void Section(
        List<BalanceSheetRow> rows,
        string title,
        string noun,
        IReadOnlyList<FinancialStatementLineItem> lines,
        IReadOnlyDictionary<Guid, AccountItem>? chart,
        List<BalanceSheetRow> results,
        decimal total,
        string totalTitle,
        bool grand)
    {
        rows.Add(new(BalanceSheetRowKind.Section, string.Empty, title));
        var groups = lines
            .GroupBy(line => GroupOf(line.AccountId, chart))
            .ToList();

        if (groups.All(g => g.Key is null))
        {
            rows.AddRange(lines.Select(Line));
            rows.AddRange(results);
            rows.Add(new(grand ? BalanceSheetRowKind.GrandTotal : BalanceSheetRowKind.SectionTotal, string.Empty, totalTitle, Total: total));
            return;
        }

        // Los grupos del plan van en orden de código; las cuentas sin grupo, al final.
        foreach (var group in groups.OrderBy(g => g.Key is null).ThenBy(g => g.Key?.Code, StringComparer.Ordinal))
        {
            var name = group.Key?.Name ?? OtherAccounts;
            rows.Add(new(BalanceSheetRowKind.Group, group.Key?.Code ?? string.Empty, name, Indented: true));
            rows.AddRange(group.Select(line => Line(line) with { Indented = true }));
            rows.Add(new(BalanceSheetRowKind.GroupTotal, string.Empty,
                group.Key is null ? $"Total otras cuentas de {noun}" : $"Total {name.ToLower(CultureInfo.CurrentCulture)}",
                Subtotal: group.Sum(line => line.Amount), Indented: true));
        }

        if (results.Count > 0)
        {
            rows.AddRange(results.Select(r => r with { Partial = null, Subtotal = r.Partial }));
        }

        rows.Add(new(grand ? BalanceSheetRowKind.GrandTotal : BalanceSheetRowKind.SectionTotal, string.Empty, totalTitle, Total: total));
    }

    private static BalanceSheetRow Line(FinancialStatementLineItem line) =>
        new(BalanceSheetRowKind.Line, line.Code, line.NameLabel, Partial: line.Amount, Line: line);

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
