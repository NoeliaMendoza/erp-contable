namespace ERP.Modules.Accounting.Contracts;

/// <summary>
/// Parámetros para calcular el balance de comprobación de la empresa activa (ACC-04 / #36),
/// reutilizable por otros módulos como Reportes y Estados Financieros (#55).
/// </summary>
/// <param name="From">Fecha contable inicial inclusiva del intervalo analizado.</param>
/// <param name="To">Fecha contable final inclusiva del intervalo analizado.</param>
/// <param name="AccountFilter">Filtro opcional por coincidencia parcial en código o nombre de cuenta.</param>
/// <param name="IncludeZeroAccounts">Si es <see langword="true"/>, incluye cuentas sin saldo ni movimientos hasta <paramref name="To"/>.</param>
public sealed record TrialBalanceQuery(
    DateOnly From,
    DateOnly To,
    string? AccountFilter = null,
    bool IncludeZeroAccounts = false);

/// <summary>
/// Fila del balance de comprobación para una cuenta contable.
/// Incluye sumas anteriores, saldo inicial antes de <c>From</c>, movimientos dentro de
/// <c>[From, To]</c> y saldo final acumulado hasta <c>To</c>.
/// </summary>
public sealed record TrialBalanceLine(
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

/// <summary>
/// Totales de sumas y saldos del balance de comprobación. En un libro mayor sin filtro por cuenta,
/// cada par Debe/Haber y Deudor/Acreedor debe coincidir exactamente.
/// </summary>
public sealed record TrialBalanceTotals(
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

/// <summary>
/// Conciliación global contra todos los asientos contabilizados de la empresa activa hasta <c>To</c>,
/// incluidos asientos automáticos, manuales, ajustes, devoluciones y reversos totales o parciales.
/// </summary>
public sealed record TrialBalanceReconciliation(
    int EntriesBeforeFromCount,
    int EntriesInPeriodCount,
    int TotalEntriesUpToToCount,
    TrialBalanceTotals LedgerTotals,
    bool IsBalanced);

/// <summary>
/// Resultado completo del balance de comprobación de una empresa para un rango de fechas inclusivo.
/// </summary>
public sealed record TrialBalanceReport(
    DateOnly From,
    DateOnly To,
    string? AccountFilter,
    bool IncludeZeroAccounts,
    IReadOnlyList<TrialBalanceLine> Lines,
    TrialBalanceTotals Totals,
    TrialBalanceReconciliation Reconciliation);

/// <summary>
/// Contrato público de consulta del balance de comprobación de la empresa activa (#36),
/// pensado también para su reutilización en los estados financieros de #55.
/// </summary>
public interface ITrialBalanceService
{
    Task<TrialBalanceReport> GetAsync(TrialBalanceQuery query, CancellationToken cancellationToken = default);
}
