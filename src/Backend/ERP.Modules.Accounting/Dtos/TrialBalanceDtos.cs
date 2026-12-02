namespace ERP.Modules.Accounting.Dtos;

/// <summary>Fila HTTP del balance de comprobación por cuenta.</summary>
public sealed record TrialBalanceLineResponse(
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
    decimal NaturalClosingBalance);

/// <summary>Totales de columnas del balance de comprobación.</summary>
public sealed record TrialBalanceTotalsResponse(
    decimal OpeningDebit,
    decimal OpeningCredit,
    decimal OpeningDebtorBalance,
    decimal OpeningCreditorBalance,
    decimal PeriodDebit,
    decimal PeriodCredit,
    decimal ClosingDebit,
    decimal ClosingCredit,
    decimal ClosingDebtorBalance,
    decimal ClosingCreditorBalance);

/// <summary>Conciliación con los asientos contabilizados del libro diario hasta la fecha final.</summary>
public sealed record TrialBalanceReconciliationResponse(
    int EntriesBeforeFromCount,
    int EntriesInPeriodCount,
    int TotalEntriesUpToToCount,
    TrialBalanceTotalsResponse LedgerTotals,
    bool IsBalanced);

/// <summary>Respuesta HTTP del balance de comprobación por rango de fechas inclusivo.</summary>
public sealed record TrialBalanceResponse(
    DateOnly From,
    DateOnly To,
    string? AccountFilter,
    bool IncludeZeroAccounts,
    IReadOnlyList<TrialBalanceLineResponse> Items,
    TrialBalanceTotalsResponse Totals,
    TrialBalanceReconciliationResponse Reconciliation);
