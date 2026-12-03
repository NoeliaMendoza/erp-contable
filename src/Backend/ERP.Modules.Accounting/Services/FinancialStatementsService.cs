using ERP.BuildingBlocks.Domain;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Models;

namespace ERP.Modules.Accounting.Services;

/// <summary>
/// Genera el estado de resultados y el estado de situación financiera reutilizando
/// <see cref="ITrialBalanceService"/> (#55). Clasifica exclusivamente por <see cref="AccountKind"/>
/// (nunca por nombres ni códigos fijos), contempla cuentas de naturaleza contraria, conserva cuentas
/// inactivas con histórico, evita el doble conteo de cuentas padre o resultados ya cerrados y
/// garantiza <c>Activo = Pasivo + Patrimonio</c>.
/// </summary>
public sealed class FinancialStatementsService(ITrialBalanceService trialBalance) : IFinancialStatementsService
{
    public async Task<IncomeStatementReport> GetIncomeStatementAsync(
        IncomeStatementQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.From > query.To)
        {
            throw new DomainException("income_statement_date_range_invalid",
                "La fecha inicial no puede ser posterior a la final.");
        }

        var trial = await trialBalance.GetAsync(
            new TrialBalanceQuery(query.From, query.To, IncludeZeroAccounts: false),
            cancellationToken);

        var incomeLines = new List<FinancialStatementLine>();
        var expenseLines = new List<FinancialStatementLine>();

        foreach (var line in trial.Lines)
        {
            if (line.PeriodDebit == 0m && line.PeriodCredit == 0m)
            {
                continue;
            }

            if (line.Kind == nameof(AccountKind.Income))
            {
                AddIfNonZero(incomeLines, line, line.PeriodDebit, line.PeriodCredit, creditNormal: true);
            }
            else if (line.Kind == nameof(AccountKind.Expense))
            {
                AddIfNonZero(expenseLines, line, line.PeriodDebit, line.PeriodCredit, creditNormal: false);
            }
        }

        var totalIncome = incomeLines.Sum(l => l.Amount);
        var totalExpenses = expenseLines.Sum(l => l.Amount);
        var netIncome = totalIncome - totalExpenses;

        return new IncomeStatementReport(
            query.From,
            query.To,
            incomeLines,
            expenseLines,
            totalIncome,
            totalExpenses,
            netIncome,
            netIncome > 0m,
            netIncome < 0m);
    }

    public async Task<BalanceSheetReport> GetBalanceSheetAsync(
        BalanceSheetQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Una sola consulta al balance de comprobación con corte al 1 de enero del año de AsOfDate
        // separa dentro de la misma instantánea MVCC:
        // - saldos anteriores (< 1 de enero) para resultados acumulados no cerrados de ejercicios previos,
        // - movimientos del ejercicio corriente ([1 de enero, AsOfDate]) para el resultado del período,
        // - saldos finales acumulados (<= AsOfDate) para Activo, Pasivo y Patrimonio registrado.
        var yearStart = new DateOnly(query.AsOfDate.Year, 1, 1);
        var trial = await trialBalance.GetAsync(
            new TrialBalanceQuery(yearStart, query.AsOfDate, IncludeZeroAccounts: false),
            cancellationToken);

        var assetLines = new List<FinancialStatementLine>();
        var liabilityLines = new List<FinancialStatementLine>();
        var equityLines = new List<FinancialStatementLine>();

        decimal priorIncome = 0m;
        decimal priorExpenses = 0m;
        decimal currentIncome = 0m;
        decimal currentExpenses = 0m;

        foreach (var line in trial.Lines)
        {
            switch (line.Kind)
            {
                case nameof(AccountKind.Asset):
                    AddIfNonZero(assetLines, line, line.ClosingDebit, line.ClosingCredit, creditNormal: false);
                    break;
                case nameof(AccountKind.Liability):
                    AddIfNonZero(liabilityLines, line, line.ClosingDebit, line.ClosingCredit, creditNormal: true);
                    break;
                case nameof(AccountKind.Equity):
                    AddIfNonZero(equityLines, line, line.ClosingDebit, line.ClosingCredit, creditNormal: true);
                    break;
                case nameof(AccountKind.Income):
                    priorIncome += line.OpeningCredit - line.OpeningDebit;
                    currentIncome += line.PeriodCredit - line.PeriodDebit;
                    break;
                case nameof(AccountKind.Expense):
                    priorExpenses += line.OpeningDebit - line.OpeningCredit;
                    currentExpenses += line.PeriodDebit - line.PeriodCredit;
                    break;
            }
        }

        var totalAssets = assetLines.Sum(l => l.Amount);
        var totalLiabilities = liabilityLines.Sum(l => l.Amount);
        var equityAccountsTotal = equityLines.Sum(l => l.Amount);
        var priorPeriodsNetResult = priorIncome - priorExpenses;
        var currentPeriodNetResult = currentIncome - currentExpenses;
        var totalEquity = equityAccountsTotal + priorPeriodsNetResult + currentPeriodNetResult;
        var totalLiabilitiesAndEquity = totalLiabilities + totalEquity;
        var difference = totalAssets - totalLiabilitiesAndEquity;

        return new BalanceSheetReport(
            query.AsOfDate,
            assetLines,
            liabilityLines,
            equityLines,
            totalAssets,
            totalLiabilities,
            equityAccountsTotal,
            priorPeriodsNetResult,
            currentPeriodNetResult,
            totalEquity,
            totalLiabilitiesAndEquity,
            difference,
            difference == 0m);
    }

    private static void AddIfNonZero(
        List<FinancialStatementLine> target,
        TrialBalanceLine line,
        decimal debit,
        decimal credit,
        bool creditNormal)
    {
        var amount = creditNormal ? credit - debit : debit - credit;
        if (amount == 0m)
        {
            return;
        }

        var expectedNormal = creditNormal ? nameof(NormalBalance.Credit) : nameof(NormalBalance.Debit);
        target.Add(new FinancialStatementLine(
            line.AccountId,
            line.Code,
            line.Name,
            line.Kind,
            line.NormalBalance,
            line.IsActive,
            debit,
            credit,
            amount,
            line.NormalBalance != expectedNormal));
    }
}
