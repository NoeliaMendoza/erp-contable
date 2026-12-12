using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

public sealed record CostCenterItem(Guid Id, string Code, string Name, bool IsActive,
    DateTimeOffset CreatedAtUtc, Guid? CreatedBy, DateTimeOffset? UpdatedAtUtc, Guid? UpdatedBy)
{
    public string Display => $"{Code} - {Name}" + (IsActive ? string.Empty : " [Inactivo]");
    public string StatusLabel => IsActive ? "Activo" : "Inactivo";
    public string ToggleLabel => IsActive ? "Desactivar" : "Activar";
}

public sealed record SaveCenterPayload(string Code, string Name);
public sealed record CostCenterChoice(Guid? Id, string Display);
public sealed record BudgetAccountItem(Guid Id, string Code, string Name, string Kind, string NormalBalance)
{
    public string Display => $"{Code} - {Name}";
}

public sealed record BudgetOptionsItem(IReadOnlyList<BudgetAccountItem> Accounts, IReadOnlyList<CostCenterItem> Centers);
public sealed record SaveBudgetPayload(int Year, int Month, Guid AccountId, Guid? CostCenterId, decimal Amount);
public sealed record SavedBudgetItem(Guid Id, int Year, int Month, Guid AccountId, Guid? CostCenterId, decimal Amount);
public sealed record BudgetExecutionRow(Guid AccountId, string AccountCode, string AccountName, string Kind,
    int Month, Guid? CostCenterId, string? CostCenterCode, string CostCenterName, bool CenterIsActive,
    Guid? BudgetId, decimal Budget, decimal Actual, decimal Variance, bool IsFavorable)
{
    public string AccountLabel => $"{AccountCode} - {AccountName}";
    public string MonthLabel => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(Month));
    public string CenterLabel => CostCenterName + (CenterIsActive ? string.Empty : " [Inactivo]");
    public string BudgetLabel => Budget.ToString("N2", CultureInfo.CurrentCulture);
    public string ActualLabel => Actual.ToString("N2", CultureInfo.CurrentCulture);
    public string VarianceLabel => Variance.ToString("N2", CultureInfo.CurrentCulture);
    public string FavorableLabel => IsFavorable ? "Favorable" : "Desfavorable";
    public bool IsUnfavorable => !IsFavorable;
}

/// <summary>Una fila del resumen: ingresos, costos y gastos o resultado, con su evaluación.</summary>
public sealed record BudgetSummaryRow(string Concept, decimal Budget, decimal Actual, bool IsFavorable, bool IsTotal = false)
{
    public decimal Variance => Actual - Budget;
    public string FavorableLabel => IsFavorable ? "Favorable" : "Desfavorable";
    public bool IsUnfavorable => !IsFavorable;
}

public sealed record BudgetTotalsItem(decimal IncomeBudget, decimal IncomeActual, decimal ExpenseBudget, decimal ExpenseActual)
{
    public decimal NetBudget => IncomeBudget - ExpenseBudget;
    public decimal NetActual => IncomeActual - ExpenseActual;
    public string IncomeLabel => $"Ingresos: presupuesto {IncomeBudget:N2}, real {IncomeActual:N2}";
    public string ExpenseLabel => $"Costos/gastos: presupuesto {ExpenseBudget:N2}, real {ExpenseActual:N2}";
    public string NetLabel => $"Resultado: presupuesto {NetBudget:N2}, real {NetActual:N2}, variación {NetActual - NetBudget:N2}";

    /// <summary>Más ingresos o menos costos y gastos de lo presupuestado es favorable.</summary>
    public IReadOnlyList<BudgetSummaryRow> Rows =>
    [
        new("Ingresos", IncomeBudget, IncomeActual, IncomeActual >= IncomeBudget),
        new("Costos y gastos", ExpenseBudget, ExpenseActual, ExpenseActual <= ExpenseBudget),
        new("Resultado", NetBudget, NetActual, NetActual >= NetBudget, IsTotal: true),
    ];
}

public sealed record BudgetMonthItem(int Month, BudgetTotalsItem Totals)
{
    public string Label => $"{MonthName}, {Totals.NetLabel}";
    public string MonthName => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(Month));
    public decimal NetVariance => Totals.NetActual - Totals.NetBudget;
    public bool IsUnfavorable => NetVariance < 0m;
}

public sealed record BudgetReconciliationItem(BudgetTotalsItem AllCenters, BudgetTotalsItem Assigned,
    BudgetTotalsItem WithoutCenter, bool IsReconciled);
public sealed record BudgetReportItem(int Year, int? Month, Guid? AccountId, Guid? CostCenterId, bool WithoutCenter,
    IReadOnlyList<BudgetExecutionRow> Lines, BudgetTotalsItem Totals, IReadOnlyList<BudgetMonthItem> Months,
    BudgetReconciliationItem Reconciliation);

public sealed class BudgetApi(ErpApiClient api)
{
    public Task<PagedResult<CostCenterItem>> CentersAsync(int page, int pageSize, string? search, bool? active,
        CancellationToken ct = default) => api.GetAsync<PagedResult<CostCenterItem>>(
            $"api/v1/accounting/cost-centers?page={page}&pageSize={pageSize}"
            + (string.IsNullOrWhiteSpace(search) ? string.Empty : "&search=" + Uri.EscapeDataString(search))
            + (active.HasValue ? "&isActive=" + (active.Value ? "true" : "false") : string.Empty), ct);

    public Task<CostCenterItem> SaveCenterAsync(Guid? id, SaveCenterPayload request, CancellationToken ct = default) =>
        api.SendJsonAsync<CostCenterItem>(id.HasValue ? HttpMethod.Put : HttpMethod.Post,
            "api/v1/accounting/cost-centers" + (id.HasValue ? $"/{id:D}" : string.Empty), request, ct);

    public Task<CostCenterItem> StatusAsync(Guid id, bool active, CancellationToken ct = default) =>
        api.SendJsonAsync<CostCenterItem>(HttpMethod.Patch, $"api/v1/accounting/cost-centers/{id:D}/status", new { isActive = active }, ct);

    public Task<BudgetOptionsItem> OptionsAsync(CancellationToken ct = default) =>
        api.GetAsync<BudgetOptionsItem>("api/v1/accounting/budgets/options", ct);

    public Task<SavedBudgetItem> SaveBudgetAsync(SaveBudgetPayload payload, CancellationToken ct = default) =>
        api.SendJsonAsync<SavedBudgetItem>(HttpMethod.Put, "api/v1/accounting/budgets", payload, ct);

    public Task<BudgetReportItem> ReportAsync(int year, int? month, Guid? account, Guid? center, bool withoutCenter,
        CancellationToken ct = default) => api.GetAsync<BudgetReportItem>(
            $"api/v1/accounting/budgets?year={year}&withoutCenter=" + (withoutCenter ? "true" : "false")
            + (month.HasValue ? $"&month={month}" : string.Empty)
            + (account.HasValue ? $"&accountId={account:D}" : string.Empty)
            + (center.HasValue ? $"&costCenterId={center:D}" : string.Empty), ct);
}
