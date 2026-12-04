using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

/// <summary>Libro mayor por cuenta y rango inclusivo de fechas de la empresa activa (#55).</summary>
[Route(ApiRoutes.V1 + "/accounting/ledger")]
[Tags("Accounting")]
public sealed class GeneralLedgerController(IGeneralLedgerService service, TimeProvider time) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(AccountingPermissions.EntriesRead)]
    public async Task<ActionResult<GeneralLedgerResponse>> Get(
        [FromQuery] Guid? accountId = null,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (accountId is null || accountId == Guid.Empty)
        {
            ModelState.AddModelError(nameof(accountId), "Seleccione la cuenta contable para consultar el libro mayor.");
            return ValidationProblem(ModelState);
        }

        if (from.HasValue != to.HasValue)
        {
            ModelState.AddModelError(from.HasValue ? nameof(to) : nameof(from),
                "Indique tanto la fecha inicial como la final del libro mayor.");
            return ValidationProblem(ModelState);
        }

        var (effectiveFrom, effectiveTo) = from.HasValue && to.HasValue
            ? (from.Value, to.Value)
            : EcuadorClock.CurrentMonth(time);

        var report = await service.GetAsync(
            new GeneralLedgerQuery(accountId.Value, effectiveFrom, effectiveTo, page, pageSize),
            ct);

        return Ok(new GeneralLedgerResponse(
            report.AccountId,
            report.Code,
            report.Name,
            report.Kind,
            report.NormalBalance,
            report.AllowsPosting,
            report.IsActive,
            report.From,
            report.To,
            report.OpeningDebit,
            report.OpeningCredit,
            report.OpeningBalance,
            report.PeriodDebit,
            report.PeriodCredit,
            report.ClosingDebit,
            report.ClosingCredit,
            report.ClosingBalance,
            new PagedResult<GeneralLedgerMovementResponse>(
                report.Movements.Items.Select(m => new GeneralLedgerMovementResponse(
                    m.JournalEntryId,
                    m.AccountingDate,
                    m.PostedAtUtc,
                    m.Description,
                    m.Status,
                    m.SourceModule,
                    m.SourceDocumentType,
                    m.SourceDocumentId,
                    m.LineNumber,
                    m.Debit,
                    m.Credit,
                    m.Memo,
                    m.RunningBalance)).ToList(),
                report.Movements.TotalCount,
                report.Movements.Page,
                report.Movements.PageSize)));
    }
}
