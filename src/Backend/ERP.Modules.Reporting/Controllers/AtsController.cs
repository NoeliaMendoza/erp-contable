using System.Text.Json.Serialization;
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
        [FromQuery] bool periodReviewed, CancellationToken ct) => service.GetAsync(year, month, ct, periodReviewed);

    [HttpPost("export")]
    public async Task<FileContentResult> Export(AtsExportRequest request, CancellationToken ct)
    {
        var file = await service.ExportAsync(request.Year, request.Month, request.PeriodReviewed, ct);
        return File(file.Content, "application/xml", file.Name);
    }
}

public sealed record AtsExportRequest([property: JsonRequired] int Year, [property: JsonRequired] int Month,
    [property: JsonRequired] bool PeriodReviewed);
