using ERP.Infrastructure.Web;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Accounting.Controllers;

[Route(ApiRoutes.V1 + "/accounting/budgets")]
[Tags("Accounting")]
public sealed class BudgetsController(BudgetService service, IBudgetExecutionService execution) : ApiControllerBase
{
    [HttpGet("options")]
    [RequirePermission(AccountingPermissions.BudgetsRead)]
    public Task<BudgetOptionsResponse> Options(CancellationToken ct) => service.OptionsAsync(ct);

    [HttpGet]
    [RequirePermission(AccountingPermissions.BudgetsRead)]
    public Task<BudgetExecutionReport> Report([FromQuery] int year, [FromQuery] int? month = null,
        [FromQuery] Guid? accountId = null, [FromQuery] Guid? costCenterId = null,
        [FromQuery] bool withoutCenter = false, CancellationToken ct = default) =>
        execution.GetAsync(new BudgetExecutionQuery(year, month, accountId, costCenterId, withoutCenter), ct);

    [HttpPut]
    [RequirePermission(AccountingPermissions.BudgetsWrite)]
    public Task<BudgetLineResponse> Save(SaveBudgetRequest request, CancellationToken ct) => service.SaveAsync(request, ct);
}
