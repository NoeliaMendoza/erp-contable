namespace ERP.Modules.Accounting.Contracts;

public sealed record BudgetExecutionQuery(int Year, int? Month = null, Guid? AccountId = null,
    Guid? CostCenterId = null, bool WithoutCenter = false);

public sealed record BudgetExecutionLine(Guid AccountId, string AccountCode, string AccountName, string Kind,
    int Month, Guid? CostCenterId, string? CostCenterCode, string CostCenterName, bool CenterIsActive,
    Guid? BudgetId, decimal Budget, decimal Actual, decimal Variance, bool IsFavorable);

/// <summary>Ingresos y gastos se presentan por separado; resultado = ingresos - gastos.</summary>
public sealed record BudgetExecutionTotals(decimal IncomeBudget, decimal IncomeActual, decimal ExpenseBudget,
    decimal ExpenseActual)
{
    public decimal NetBudget => IncomeBudget - ExpenseBudget;
    public decimal NetActual => IncomeActual - ExpenseActual;
    public decimal NetVariance => NetActual - NetBudget;
}

public sealed record BudgetMonthlyTotal(int Month, BudgetExecutionTotals Totals);

/// <summary>Totales de todas las cuentas/centros del intervalo, anteriores a los filtros de cuenta/centro.</summary>
public sealed record BudgetExecutionReconciliation(BudgetExecutionTotals AllCenters,
    BudgetExecutionTotals Assigned, BudgetExecutionTotals WithoutCenter, bool IsReconciled);

public sealed record BudgetExecutionReport(int Year, int? Month, Guid? AccountId, Guid? CostCenterId,
    bool WithoutCenter, IReadOnlyList<BudgetExecutionLine> Lines, BudgetExecutionTotals Totals,
    IReadOnlyList<BudgetMonthlyTotal> Months, BudgetExecutionReconciliation Reconciliation);

/// <summary>Consulta pública para Reportes sin acceder a las tablas de Contabilidad (#66).</summary>
public interface IBudgetExecutionService
{
    Task<BudgetExecutionReport> GetAsync(BudgetExecutionQuery query, CancellationToken cancellationToken = default);
}
