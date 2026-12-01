using ERP.Infrastructure.Web;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Platform.Controllers;

[Route(ApiRoutes.V1 + "/tenant/users")]
[Tags("Platform")]
public sealed class MembershipsController(MembershipRoleService service) : ApiControllerBase
{
    [HttpGet]
    [RequirePermission(PlatformPermissions.UsersManage)]
    public Task<IReadOnlyList<TenantUserResponse>> List(CancellationToken ct) => service.ListUsersAsync(ct);

    [HttpPost]
    [RequirePermission(PlatformPermissions.UsersManage)]
    [ProducesResponseType<TenantUserResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Invite(InviteUserRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || !System.Net.Mail.MailAddress.TryCreate(request.Email.Trim(), out _))
        {
            ModelState.AddModelError(nameof(request.Email), "Ingrese un correo válido.");
            return ValidationProblem(ModelState);
        }
        var user = await service.InviteAsync(request, ct);
        return StatusCode(StatusCodes.Status201Created, user);
    }

    [HttpPatch("{membershipId:guid}/status")]
    [RequirePermission(PlatformPermissions.UsersManage)]
    public async Task<IActionResult> SetStatus(Guid membershipId, SetMembershipStatusRequest request, CancellationToken ct)
    {
        await service.SetStatusAsync(membershipId, request.IsActive, ct);
        return Ok(new { updated = true });
    }

    [HttpPut("{membershipId:guid}/roles")]
    [RequirePermission(PlatformPermissions.RolesManage)]
    public async Task<IActionResult> AssignRoles(Guid membershipId, AssignRolesRequest request, CancellationToken ct)
    {
        await service.AssignRolesAsync(membershipId, request.RoleIds, ct);
        return Ok(new { updated = true });
    }
}
