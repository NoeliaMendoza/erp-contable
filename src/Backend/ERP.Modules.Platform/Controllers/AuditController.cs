using ERP.Infrastructure.Web;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Platform.Controllers;

[Route(ApiRoutes.V1 + "/tenant/audit")]
[Tags("Platform")]
public sealed class AuditController(PlatformService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(PlatformPermissions.AuditRead)]
    public async Task<IActionResult> List([FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc, [FromQuery] Guid? actorUserId, [FromQuery] string? action, CancellationToken ct)
    {
        if (fromUtc is not null && toUtc is not null && fromUtc > toUtc)
        {
            ModelState.AddModelError(nameof(fromUtc), "La fecha inicial debe ser anterior o igual a la fecha final.");
            return ValidationProblem(ModelState);
        }
        return Ok(await service.GetAuditAsync(fromUtc, toUtc, actorUserId, action, ct));
    }
}
