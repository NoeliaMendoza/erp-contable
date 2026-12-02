using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

/// <summary>Balance de comprobación por rango de fechas inclusivo y cuenta de la empresa activa (#36).</summary>
[Route(ApiRoutes.V1 + "/accounting/trial-balance")]
[Tags("Accounting")]
public sealed class TrialBalanceController(ITrialBalanceService service, TimeProvider time) : ApiControllerBase
{
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    [HttpGet]
    [RequirePermission(AccountingPermissions.EntriesRead)]
    public async Task<ActionResult<TrialBalanceResponse>> Get(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] string? account = null,
        [FromQuery] bool includeZero = false,
        CancellationToken ct = default)
    {
        if (from.HasValue != to.HasValue)
        {
            ModelState.AddModelError(from.HasValue ? nameof(to) : nameof(from),
                "Indique tanto la fecha inicial como la final del balance.");
            return ValidationProblem(ModelState);
        }

        DateOnly effectiveFrom;
        DateOnly effectiveTo;
        if (from.HasValue && to.HasValue)
        {
            effectiveFrom = from.Value;
            effectiveTo = to.Value;
        }
        else
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), EcuadorTimeZone).DateTime);
            effectiveFrom = new DateOnly(today.Year, today.Month, 1);
            effectiveTo = new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        }

        var report = await service.GetAsync(new TrialBalanceQuery(effectiveFrom, effectiveTo, account, includeZero), ct);
        return Ok(Map(report));
    }

    private static TrialBalanceResponse Map(TrialBalanceReport report) =>
        new(
            report.From,
            report.To,
            report.AccountFilter,
            report.IncludeZeroAccounts,
            report.Lines.Select(l => new TrialBalanceLineResponse(
                l.AccountId,
                l.Code,
                l.Name,
                l.Kind,
                l.NormalBalance,
                l.AllowsPosting,
                l.IsActive,
                l.OpeningDebit,
                l.OpeningCredit,
                l.OpeningDebtorBalance,
                l.OpeningCreditorBalance,
                l.PeriodDebit,
                l.PeriodCredit,
                l.ClosingDebit,
                l.ClosingCredit,
                l.ClosingDebtorBalance,
                l.ClosingCreditorBalance,
                l.NaturalClosingBalance)).ToList(),
            MapTotals(report.Totals),
            new TrialBalanceReconciliationResponse(
                report.Reconciliation.EntriesBeforeFromCount,
                report.Reconciliation.EntriesInPeriodCount,
                report.Reconciliation.TotalEntriesUpToToCount,
                MapTotals(report.Reconciliation.LedgerTotals),
                report.Reconciliation.IsBalanced));

    private static TrialBalanceTotalsResponse MapTotals(TrialBalanceTotals t) =>
        new(
            t.OpeningDebit,
            t.OpeningCredit,
            t.OpeningDebtorBalance,
            t.OpeningCreditorBalance,
            t.PeriodDebit,
            t.PeriodCredit,
            t.ClosingDebit,
            t.ClosingCredit,
            t.ClosingDebtorBalance,
            t.ClosingCreditorBalance);
}
