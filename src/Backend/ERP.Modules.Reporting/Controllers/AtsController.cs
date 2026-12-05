using ERP.Infrastructure.Web;
using ERP.Modules.Reporting.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ERP.Modules.Reporting.Controllers;

[Route(ApiRoutes.V1 + "/reporting/ats")]
[RequirePermission(ReportingPermissions.TaxReconciliationRead)]
public sealed class AtsController(AtsPreviewService service) : ApiControllerBase
{
    [HttpGet("preview")]
    public Task<AtsPreviewResponse> Preview([FromQuery, BindRequired] int year, [FromQuery, BindRequired] int month,
        CancellationToken ct) => service.GetAsync(year, month, ct);
}
