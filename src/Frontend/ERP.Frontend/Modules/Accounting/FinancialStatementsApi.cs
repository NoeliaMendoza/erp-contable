using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

// Espejo del contrato HTTP de estados financieros (#55); no referencia la implementación del backend.

public sealed record FinancialStatementLineItem(
    Guid AccountId,
    string Code,
    string Name,
    string Kind,
    string NormalBalance,
    bool IsActive,
    decimal Debit,
    decimal Credit,
    decimal Amount,
    bool IsContraNature)
{
    public string AccountLabel => IsActive ? $"{Code} - {Name}" : $"{Code} - {Name} [Inactiva]";

    public string NatureNote => IsContraNature ? "Naturaleza contraria" : string.Empty;

    public string NameLabel => IsActive ? Name : $"{Name} (inactiva)";

    public string DebitLabel => Debit.ToString("N2", CultureInfo.CurrentCulture);

    public string CreditLabel => Credit.ToString("N2", CultureInfo.CurrentCulture);

    public string AmountLabel => Amount.ToString("N2", CultureInfo.CurrentCulture);
}

public sealed record IncomeStatementItem(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<FinancialStatementLineItem> IncomeLines,
    IReadOnlyList<FinancialStatementLineItem> ExpenseLines,
    decimal TotalIncome,
    decimal TotalExpenses,
    decimal NetIncome,
    bool IsProfit,
    bool IsLoss)
{
    public string TotalIncomeLabel => TotalIncome.ToString("N2", CultureInfo.CurrentCulture);

    public string TotalExpensesLabel => TotalExpenses.ToString("N2", CultureInfo.CurrentCulture);

    public string NetIncomeLabel => NetIncome.ToString("N2", CultureInfo.CurrentCulture);

    public string ResultTitle => IsLoss ? "Pérdida del período" : IsProfit ? "Utilidad del período" : "Resultado del período";
}

public sealed record BalanceSheetItem(
    DateOnly AsOfDate,
    IReadOnlyList<FinancialStatementLineItem> AssetLines,
    IReadOnlyList<FinancialStatementLineItem> LiabilityLines,
    IReadOnlyList<FinancialStatementLineItem> EquityLines,
    decimal TotalAssets,
    decimal TotalLiabilities,
    decimal EquityAccountsTotal,
    decimal PriorPeriodsNetResult,
    decimal CurrentPeriodNetResult,
    decimal TotalEquity,
    decimal TotalLiabilitiesAndEquity,
    decimal Difference,
    bool IsBalanced)
{
    public string TotalAssetsLabel => TotalAssets.ToString("N2", CultureInfo.CurrentCulture);

    public string TotalLiabilitiesLabel => TotalLiabilities.ToString("N2", CultureInfo.CurrentCulture);

    public string EquityAccountsTotalLabel => EquityAccountsTotal.ToString("N2", CultureInfo.CurrentCulture);

    public string PriorPeriodsNetResultLabel => PriorPeriodsNetResult.ToString("N2", CultureInfo.CurrentCulture);

    public string CurrentPeriodNetResultLabel => CurrentPeriodNetResult.ToString("N2", CultureInfo.CurrentCulture);

    public string TotalEquityLabel => TotalEquity.ToString("N2", CultureInfo.CurrentCulture);

    public string TotalLiabilitiesAndEquityLabel => TotalLiabilitiesAndEquity.ToString("N2", CultureInfo.CurrentCulture);

    public string DifferenceLabel => Difference.ToString("N2", CultureInfo.CurrentCulture);
}

public sealed class FinancialStatementsApi(ErpApiClient api)
{
    public Task<IncomeStatementItem> GetIncomeStatementAsync(
        DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var query = $"from={from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            + $"&to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

        return api.GetAsync<IncomeStatementItem>("api/v1/accounting/statements/income-statement?" + query, ct);
    }

    public Task<BalanceSheetItem> GetBalanceSheetAsync(DateOnly asOfDate, CancellationToken ct = default)
    {
        var query = $"asOf={asOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        return api.GetAsync<BalanceSheetItem>("api/v1/accounting/statements/balance-sheet?" + query, ct);
    }
}
