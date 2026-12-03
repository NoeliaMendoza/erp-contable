namespace ERP.Modules.Accounting.Dtos;

/// <summary>Línea HTTP de un estado financiero clasificada por <c>AccountKind</c> (#55).</summary>
public sealed record FinancialStatementLineResponse(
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

/// <summary>Respuesta HTTP del estado de resultados para un rango inclusivo de fechas (#55).</summary>
public sealed record IncomeStatementResponse(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<FinancialStatementLineResponse> IncomeLines,
    IReadOnlyList<FinancialStatementLineResponse> ExpenseLines,
    decimal TotalIncome,
    decimal TotalExpenses,
    decimal NetIncome,
    bool IsProfit,
    bool IsLoss);

/// <summary>Respuesta HTTP del estado de situación financiera a una fecha de corte (#55).</summary>
public sealed record BalanceSheetResponse(
    DateOnly AsOfDate,
    IReadOnlyList<FinancialStatementLineResponse> AssetLines,
    IReadOnlyList<FinancialStatementLineResponse> LiabilityLines,
    IReadOnlyList<FinancialStatementLineResponse> EquityLines,
    decimal TotalAssets,
    decimal TotalLiabilities,
    decimal EquityAccountsTotal,
    decimal PriorPeriodsNetResult,
    decimal CurrentPeriodNetResult,
    decimal TotalEquity,
    decimal TotalLiabilitiesAndEquity,
    decimal Difference,
    bool IsBalanced);
