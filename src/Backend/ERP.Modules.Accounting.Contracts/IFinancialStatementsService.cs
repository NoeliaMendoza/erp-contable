namespace ERP.Modules.Accounting.Contracts;

/// <summary>Parámetros del estado de resultados por rango inclusivo de fechas contables (#55).</summary>
public sealed record IncomeStatementQuery(DateOnly From, DateOnly To);

/// <summary>Parámetros del estado de situación financiera acumulado hasta una fecha de corte (#55).</summary>
public sealed record BalanceSheetQuery(DateOnly AsOfDate);

/// <summary>
/// Línea de un estado financiero clasificada por <c>AccountKind</c> y expresada según la
/// naturaleza de su grupo (indicando en <see cref="IsContraNature"/> cuando la cuenta tiene
/// naturaleza contraria al grupo o saldo de signo contrario).
/// </summary>
public sealed record FinancialStatementLine(
    Guid AccountId,
    string Code,
    string Name,
    string Kind,
    string NormalBalance,
    bool IsActive,
    decimal Debit,
    decimal Credit,
    decimal Amount,
    bool IsContraNature);

/// <summary>
/// Estado de resultados del intervalo inclusivo <c>[From, To]</c> calculado a partir de
/// <see cref="ITrialBalanceService"/>: ingresos (<c>Income</c>: Haber - Debe) menos gastos
/// (<c>Expense</c>: Debe - Haber).
/// </summary>
public sealed record IncomeStatementReport(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<FinancialStatementLine> IncomeLines,
    IReadOnlyList<FinancialStatementLine> ExpenseLines,
    decimal TotalIncome,
    decimal TotalExpenses,
    decimal NetIncome,
    bool IsProfit,
    bool IsLoss);

/// <summary>
/// Estado de situación financiera acumulado hasta <see cref="AsOfDate"/> calculado a partir de
/// <see cref="ITrialBalanceService"/>. Separa el patrimonio contabilizado
/// (<see cref="EquityAccountsTotal"/>), los resultados acumulados de ejercicios anteriores aún no
/// cerrados (<see cref="PriorPeriodsNetResult"/>) y el resultado del ejercicio corriente
/// (<see cref="CurrentPeriodNetResult"/>) para evitar doble conteo y cumplir
/// <c>Activo = Pasivo + Patrimonio</c>.
/// </summary>
public sealed record BalanceSheetReport(
    DateOnly AsOfDate,
    IReadOnlyList<FinancialStatementLine> AssetLines,
    IReadOnlyList<FinancialStatementLine> LiabilityLines,
    IReadOnlyList<FinancialStatementLine> EquityLines,
    decimal TotalAssets,
    decimal TotalLiabilities,
    decimal EquityAccountsTotal,
    decimal PriorPeriodsNetResult,
    decimal CurrentPeriodNetResult,
    decimal TotalEquity,
    decimal TotalLiabilitiesAndEquity,
    decimal Difference,
    bool IsBalanced);

/// <summary>Contrato público de los estados financieros iniciales (#55).</summary>
public interface IFinancialStatementsService
{
    Task<IncomeStatementReport> GetIncomeStatementAsync(
        IncomeStatementQuery query,
        CancellationToken cancellationToken = default);

    Task<BalanceSheetReport> GetBalanceSheetAsync(
        BalanceSheetQuery query,
        CancellationToken cancellationToken = default);
}
