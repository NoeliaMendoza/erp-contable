using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

/// <summary>Estados financieros iniciales calculados desde el balance de comprobación (#55).</summary>
[Route(ApiRoutes.V1 + "/accounting/statements")]
[Tags("Accounting")]
public sealed class FinancialStatementsController(IFinancialStatementsService service, TimeProvider time) : ApiControllerBase
{
    [HttpGet("income-statement")]
    [RequirePermission(AccountingPermissions.EntriesRead)]
    public async Task<ActionResult<IncomeStatementResponse>> IncomeStatement(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        CancellationToken ct = default)
    {
        if (from.HasValue != to.HasValue)
        {
            ModelState.AddModelError(from.HasValue ? nameof(to) : nameof(from),
                "Indique tanto la fecha inicial como la final del estado de resultados.");
            return ValidationProblem(ModelState);
        }

        var (effectiveFrom, effectiveTo) = from.HasValue && to.HasValue
            ? (from.Value, to.Value)
            : EcuadorClock.CurrentMonth(time);

        var report = await service.GetIncomeStatementAsync(new IncomeStatementQuery(effectiveFrom, effectiveTo), ct);
        return Ok(new IncomeStatementResponse(
            report.From,
            report.To,
            report.IncomeLines.Select(MapLine).ToList(),
            report.ExpenseLines.Select(MapLine).ToList(),
            report.TotalIncome,
            report.TotalExpenses,
            report.NetIncome,
            report.IsProfit,
            report.IsLoss));
    }

    [HttpGet("balance-sheet")]
    [RequirePermission(AccountingPermissions.EntriesRead)]
    public async Task<ActionResult<BalanceSheetResponse>> BalanceSheet(
        [FromQuery] DateOnly? asOf = null,
        CancellationToken ct = default)
    {
        var effectiveAsOf = asOf ?? EcuadorClock.Today(time);
        var report = await service.GetBalanceSheetAsync(new BalanceSheetQuery(effectiveAsOf), ct);
        return Ok(new BalanceSheetResponse(
            report.AsOfDate,
            report.AssetLines.Select(MapLine).ToList(),
            report.LiabilityLines.Select(MapLine).ToList(),
            report.EquityLines.Select(MapLine).ToList(),
            report.TotalAssets,
            report.TotalLiabilities,
            report.EquityAccountsTotal,
            report.PriorPeriodsNetResult,
            report.CurrentPeriodNetResult,
            report.TotalEquity,
            report.TotalLiabilitiesAndEquity,
            report.Difference,
            report.IsBalanced));
    }

    private static FinancialStatementLineResponse MapLine(FinancialStatementLine line) =>
        new(
            line.AccountId,
            line.Code,
            line.Name,
            line.Kind,
            line.NormalBalance,
            line.IsActive,
            line.Debit,
            line.Credit,
            line.Amount,
            line.IsContraNature);
}
