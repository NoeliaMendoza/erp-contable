using ERP.Infrastructure.Web;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Platform.Controllers;

[Route(ApiRoutes.V1 + "/tenant/roles")]
[Tags("Platform")]
public sealed class RolesController(MembershipRoleService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(PlatformPermissions.RolesManage)]
    public Task<IReadOnlyList<RoleResponse>> List(CancellationToken ct) => service.ListRolesAsync(ct);

    [HttpGet("permissions")]
    [RequirePermission(PlatformPermissions.RolesManage)]
    public Task<IReadOnlyList<PlatformPermissionResponse>> Permissions(CancellationToken ct) => service.GetCatalogAsync(ct);

    [HttpPost]
    [RequirePermission(PlatformPermissions.RolesManage)]
    public async Task<IActionResult> Create(SaveRoleRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            ModelState.AddModelError(nameof(request.Name), "Escriba el nombre del rol.");
            return ValidationProblem(ModelState);
        }
        var role = await service.CreateRoleAsync(request, ct);
        return Created($"{Request.Path}/{role.Id}", role);
    }

    [HttpPut("{roleId:guid}")]
    [RequirePermission(PlatformPermissions.RolesManage)]
    public async Task<RoleResponse> Update(Guid roleId, SaveRoleRequest request, CancellationToken ct) =>
        await service.UpdateRoleAsync(roleId, request, ct);
}
