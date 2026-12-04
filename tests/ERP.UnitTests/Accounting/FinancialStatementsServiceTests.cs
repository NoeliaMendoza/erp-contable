using ERP.BuildingBlocks.Domain;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Services;

namespace ERP.UnitTests.Accounting;

/// <summary>
/// Pruebas unitarias de reglas contables de <see cref="FinancialStatementsService"/> sobre casos
/// conocidos calculados desde <see cref="ITrialBalanceService"/> (#55): clasificación exclusiva por
/// <c>AccountKind</c>, cuentas de naturaleza contraria, pérdidas, resultados anteriores sin cierre vs.
/// cerrados en patrimonio sin duplicación y ecuación <c>Activo = Pasivo + Patrimonio</c>.
/// </summary>
public sealed class FinancialStatementsServiceTests
{
    private static TrialBalanceLine Line(
        string code, string name, string kind, string normalBalance,
        decimal openingDebit, decimal openingCredit,
        decimal periodDebit, decimal periodCredit,
        bool isActive = true)
    {
        var closingDebit = openingDebit + periodDebit;
        var closingCredit = openingCredit + periodCredit;
        var openNet = openingDebit - openingCredit;
        var closeNet = closingDebit - closingCredit;
        var natural = normalBalance == "Debit" ? closeNet : -closeNet;

        return new TrialBalanceLine(
            Guid.NewGuid(), code, name, kind, normalBalance, true, isActive,
            openingDebit, openingCredit,
            openNet > 0m ? openNet : 0m, openNet < 0m ? -openNet : 0m,
            periodDebit, periodCredit,
            closingDebit, closingCredit,
            closeNet > 0m ? closeNet : 0m, closeNet < 0m ? -closeNet : 0m,
            natural);
    }

    private static TrialBalanceReport Report(DateOnly from, DateOnly to, params TrialBalanceLine[] lines)
    {
        var totals = new TrialBalanceTotals(
            lines.Sum(l => l.OpeningDebit), lines.Sum(l => l.OpeningCredit),
            lines.Sum(l => l.OpeningDebtorBalance), lines.Sum(l => l.OpeningCreditorBalance),
            lines.Sum(l => l.PeriodDebit), lines.Sum(l => l.PeriodCredit),
            lines.Sum(l => l.ClosingDebit), lines.Sum(l => l.ClosingCredit),
            lines.Sum(l => l.ClosingDebtorBalance), lines.Sum(l => l.ClosingCreditorBalance));

        return new TrialBalanceReport(
            from, to, null, false, lines, totals,
            new TrialBalanceReconciliation(1, 1, 2, totals, true));
    }

    [Fact]
    public async Task Clasifica_por_tipo_contable_y_soporta_naturaleza_contraria_e_inactivas()
    {
        // Los nombres y códigos son deliberadamente engañosos para probar que NO se usan al clasificar.
        var report = Report(new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31),
            Line("9.9.1", "Ingreso falso (es Caja)", "Asset", "Debit", 0m, 0m, 1000m, 0m),
            Line("9.9.2", "Depreciación acumulada", "Asset", "Credit", 0m, 0m, 0m, 150m),
            Line("1.1.0", "Ventas brutas", "Income", "Credit", 0m, 0m, 0m, 900m, isActive: false),
            Line("1.1.1", "Descuento sobre ventas (contra-ingreso)", "Income", "Debit", 0m, 0m, 100m, 0m),
            Line("2.2.0", "Gasto operativo", "Expense", "Debit", 0m, 0m, 300m, 0m),
            Line("2.2.1", "Bonificación proveedor (contra-gasto)", "Expense", "Credit", 0m, 0m, 0m, 50m),
            Line("3.3.0", "Capital", "Equity", "Credit", 0m, 0m, 0m, 300m));

        var service = new FinancialStatementsService(new StubTrialBalanceService(_ => report));

        var income = await service.GetIncomeStatementAsync(new IncomeStatementQuery(new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31)), TestContext.Current.CancellationToken);

        Assert.Equal(2, income.IncomeLines.Count);
        Assert.Equal(2, income.ExpenseLines.Count);
        Assert.Equal(800m, income.TotalIncome);     // 900 - 100
        Assert.Equal(250m, income.TotalExpenses);   // 300 - 50
        Assert.Equal(550m, income.NetIncome);       // 800 - 250
        Assert.True(income.IsProfit);
        Assert.False(income.IsLoss);
        Assert.Contains(income.IncomeLines, l => !l.IsActive && l.Amount == 900m);
        Assert.True(income.IncomeLines.Single(l => l.Code == "1.1.1").IsContraNature);
        Assert.True(income.ExpenseLines.Single(l => l.Code == "2.2.1").IsContraNature);

        var balance = await service.GetBalanceSheetAsync(new BalanceSheetQuery(new DateOnly(2026, 3, 31)), TestContext.Current.CancellationToken);
        Assert.Equal(850m, balance.TotalAssets);    // 1000 - 150
        Assert.True(balance.AssetLines.Single(l => l.Code == "9.9.2").IsContraNature);
        Assert.Equal(0m, balance.TotalLiabilities);
        Assert.Equal(300m, balance.EquityAccountsTotal);
        Assert.Equal(0m, balance.PriorPeriodsNetResult);
        Assert.Equal(550m, balance.CurrentPeriodNetResult);
        Assert.Equal(850m, balance.TotalEquity);
        Assert.Equal(0m, balance.Difference);
        Assert.True(balance.IsBalanced);
    }

    [Fact]
    public async Task Calcula_perdida_y_resultados_anteriores_sin_duplicar_cuando_hay_cierre_previo()
    {
        // Escenario 1: resultados del año anterior NO cerrados (opening Ingreso 200, Gasto 350 -> pérdida previa -150).
        // Año actual: Ingreso 100, Gasto 180 -> pérdida actual -80. Activo 170, Pasivo 100, Capital 300.
        var unclosedPrior = Report(new DateOnly(2027, 1, 1), new DateOnly(2027, 2, 28),
            Line("1.01", "Caja", "Asset", "Debit", 100m, 0m, 70m, 0m),
            Line("2.01", "Por pagar", "Liability", "Credit", 0m, 50m, 0m, 50m),
            Line("3.01", "Capital", "Equity", "Credit", 0m, 200m, 0m, 100m),
            Line("4.01", "Ventas", "Income", "Credit", 0m, 200m, 0m, 100m),
            Line("5.01", "Gastos", "Expense", "Debit", 350m, 0m, 180m, 0m));

        var unclosedService = new FinancialStatementsService(new StubTrialBalanceService(_ => unclosedPrior));
        var unclosedIncome = await unclosedService.GetIncomeStatementAsync(new IncomeStatementQuery(new DateOnly(2027, 1, 1), new DateOnly(2027, 2, 28)), TestContext.Current.CancellationToken);
        Assert.Equal(-80m, unclosedIncome.NetIncome);
        Assert.True(unclosedIncome.IsLoss);
        Assert.False(unclosedIncome.IsProfit);

        var unclosedBalance = await unclosedService.GetBalanceSheetAsync(new BalanceSheetQuery(new DateOnly(2027, 2, 28)), TestContext.Current.CancellationToken);
        Assert.Equal(300m, unclosedBalance.EquityAccountsTotal);
        Assert.Equal(-150m, unclosedBalance.PriorPeriodsNetResult);
        Assert.Equal(-80m, unclosedBalance.CurrentPeriodNetResult);
        Assert.Equal(70m, unclosedBalance.TotalEquity); // 300 - 150 - 80
        Assert.Equal(170m, unclosedBalance.TotalAssets);
        Assert.Equal(170m, unclosedBalance.TotalLiabilitiesAndEquity);
        Assert.True(unclosedBalance.IsBalanced);

        // Escenario 2: el mismo año anterior FUE cerrado en Equity ("Resultados acumulados" -150).
        // Las cuentas de resultados anteriores quedaron saldadas en opening (200-200 = 0 y 350-350 = 0),
        // evitando duplicar el -150 en Patrimonio.
        var closedPrior = Report(new DateOnly(2027, 1, 1), new DateOnly(2027, 2, 28),
            Line("1.01", "Caja", "Asset", "Debit", 100m, 0m, 70m, 0m),
            Line("2.01", "Por pagar", "Liability", "Credit", 0m, 50m, 0m, 50m),
            Line("3.01", "Capital", "Equity", "Credit", 0m, 200m, 0m, 100m),
            Line("3.02", "Resultados acumulados", "Equity", "Credit", 150m, 0m, 0m, 0m),
            Line("4.01", "Ventas", "Income", "Credit", 200m, 200m, 0m, 100m),
            Line("5.01", "Gastos", "Expense", "Debit", 350m, 350m, 180m, 0m));

        var closedService = new FinancialStatementsService(new StubTrialBalanceService(_ => closedPrior));
        var closedBalance = await closedService.GetBalanceSheetAsync(new BalanceSheetQuery(new DateOnly(2027, 2, 28)), TestContext.Current.CancellationToken);
        Assert.Equal(150m, closedBalance.EquityAccountsTotal);     // 300 - 150
        Assert.Equal(0m, closedBalance.PriorPeriodsNetResult);     // Ya está en Equity, no se duplica
        Assert.Equal(-80m, closedBalance.CurrentPeriodNetResult);
        Assert.Equal(70m, closedBalance.TotalEquity);
        Assert.True(closedBalance.IsBalanced);
    }

    [Fact]
    public async Task Rechaza_rango_invertido_en_estado_de_resultados()
    {
        var service = new FinancialStatementsService(new StubTrialBalanceService(q => Report(q.From, q.To)));
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            service.GetIncomeStatementAsync(new IncomeStatementQuery(new DateOnly(2026, 4, 1), new DateOnly(2026, 3, 1)), TestContext.Current.CancellationToken));

        Assert.Equal("income_statement_date_range_invalid", ex.Code);
    }

    private sealed class StubTrialBalanceService(Func<TrialBalanceQuery, TrialBalanceReport> factory) : ITrialBalanceService
    {
        public Task<TrialBalanceReport> GetAsync(TrialBalanceQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult(factory(query));
    }
}
