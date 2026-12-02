using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

// Espejo del contrato HTTP del balance de comprobación; no referencia la implementación del backend.

public sealed record TrialBalanceLineItem(
    Guid AccountId,
    string Code,
    string Name,
    string Kind,
    string NormalBalance,
    bool AllowsPosting,
    bool IsActive,
    decimal OpeningDebit,
    decimal OpeningCredit,
    decimal OpeningDebtorBalance,
    decimal OpeningCreditorBalance,
    decimal PeriodDebit,
    decimal PeriodCredit,
    decimal ClosingDebit,
    decimal ClosingCredit,
    decimal ClosingDebtorBalance,
    decimal ClosingCreditorBalance,
    decimal NaturalClosingBalance)
{
    public string AccountLabel => $"{Code} - {Name}";

    public string NatureLabel => NormalBalance == "Debit" ? "Deudora" : "Acreedora";

    public string OpeningDebtorLabel => FormatAmount(OpeningDebtorBalance);

    public string OpeningCreditorLabel => FormatAmount(OpeningCreditorBalance);

    public string PeriodDebitLabel => FormatAmount(PeriodDebit);

    public string PeriodCreditLabel => FormatAmount(PeriodCredit);

    public string ClosingDebtorLabel => FormatAmount(ClosingDebtorBalance);

    public string ClosingCreditorLabel => FormatAmount(ClosingCreditorBalance);

    public string NaturalClosingLabel => NaturalClosingBalance.ToString("N2", CultureInfo.CurrentCulture);

    private static string FormatAmount(decimal value) => value.ToString("N2", CultureInfo.CurrentCulture);
}

public sealed record TrialBalanceTotalsItem(
    decimal OpeningDebit,
    decimal OpeningCredit,
    decimal OpeningDebtorBalance,
    decimal OpeningCreditorBalance,
    decimal PeriodDebit,
    decimal PeriodCredit,
    decimal ClosingDebit,
    decimal ClosingCredit,
    decimal ClosingDebtorBalance,
    decimal ClosingCreditorBalance)
{
    public string OpeningDebtorLabel => OpeningDebtorBalance.ToString("N2", CultureInfo.CurrentCulture);

    public string OpeningCreditorLabel => OpeningCreditorBalance.ToString("N2", CultureInfo.CurrentCulture);

    public string PeriodDebitLabel => PeriodDebit.ToString("N2", CultureInfo.CurrentCulture);

    public string PeriodCreditLabel => PeriodCredit.ToString("N2", CultureInfo.CurrentCulture);

    public string ClosingDebtorLabel => ClosingDebtorBalance.ToString("N2", CultureInfo.CurrentCulture);

    public string ClosingCreditorLabel => ClosingCreditorBalance.ToString("N2", CultureInfo.CurrentCulture);
}

public sealed record TrialBalanceReconciliationItem(
    int EntriesBeforeFromCount,
    int EntriesInPeriodCount,
    int TotalEntriesUpToToCount,
    TrialBalanceTotalsItem LedgerTotals,
    bool IsBalanced);

public sealed record TrialBalanceItem(
    DateOnly From,
    DateOnly To,
    string? AccountFilter,
    bool IncludeZeroAccounts,
    IReadOnlyList<TrialBalanceLineItem> Items,
    TrialBalanceTotalsItem Totals,
    TrialBalanceReconciliationItem Reconciliation);

public sealed class TrialBalanceApi(ErpApiClient api)
{
    public Task<TrialBalanceItem> GetAsync(
        DateOnly from, DateOnly to, string? accountFilter, bool includeZero, CancellationToken ct = default)
    {
        var query = $"from={from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            + $"&to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

        if (!string.IsNullOrWhiteSpace(accountFilter))
        {
            query += "&account=" + Uri.EscapeDataString(accountFilter.Trim());
        }

        if (includeZero)
        {
            query += "&includeZero=true";
        }

        return api.GetAsync<TrialBalanceItem>("api/v1/accounting/trial-balance?" + query, ct);
    }
}
