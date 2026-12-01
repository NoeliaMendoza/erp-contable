using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Security;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Platform.Data;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Platform.Services;

/// <summary>Administración de membresías y roles dentro de la empresa validada.</summary>
public sealed class MembershipRoleService(
    PlatformDbContext db,
    ITenantContext tenant,
    IEnumerable<IPermissionProvider> providers,
    TimeProvider clock)
{
    private readonly IReadOnlyDictionary<string, PermissionDefinition> _catalog = providers
        .SelectMany(p => p.GetPermissions())
        .DistinctBy(p => p.Code)
        .ToDictionary(p => p.Code, StringComparer.Ordinal);

    public Task<IReadOnlyList<PlatformPermissionResponse>> GetCatalogAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PlatformPermissionResponse>>(_catalog.Values
            .OrderBy(p => p.Module).ThenBy(p => p.Code)
            .Select(p => new PlatformPermissionResponse(p.Code, p.Module, p.Description)).ToArray());

    public Task<IReadOnlyList<RoleResponse>> ListRolesAsync(CancellationToken ct) => db.InTenantTransactionAsync<IReadOnlyList<RoleResponse>>(async token =>
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(token);
        var permissions = await db.RolePermissions.AsNoTracking().ToListAsync(token);
        return roles.Select(r => new RoleResponse(r.Id, r.Name, r.IsSystem,
            permissions.Where(p => p.RoleId == r.Id).Select(p => p.PermissionCode).Order().ToArray())).ToArray();
    }, ct);

    public Task<IReadOnlyList<TenantUserResponse>> ListUsersAsync(CancellationToken ct) => db.InTenantTransactionAsync<IReadOnlyList<TenantUserResponse>>(async token =>
    {
        var tenantId = tenant.RequireTenantId();
        var rows = await (from m in db.Memberships.AsNoTracking().Where(m => m.TenantId == tenantId)
                          join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                          orderby u.Email
                          select new { Membership = m, User = u }).ToListAsync(token);
        var assignments = await db.MembershipRoles.AsNoTracking().ToListAsync(token);
        return rows.Select(x => new TenantUserResponse(x.Membership.Id, x.User.Id, x.User.Email, x.User.DisplayName,
            x.Membership.Status.ToString(), assignments.Where(a => a.MembershipId == x.Membership.Id).Select(a => a.RoleId).ToArray())).ToArray();
    }, ct);

    public Task<TenantUserResponse> InviteAsync(InviteUserRequest request, CancellationToken ct) => db.InTenantTransactionAsync(async token =>
    {
        var email = AppUser.NormalizeEmail(request.Email);
        var tenantId = tenant.RequireTenantId();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email && u.IsActive, token)
            ?? throw new NotFoundException("Usuario registrado", Guid.Empty);
        if (await db.Memberships.AnyAsync(m => m.TenantId == tenantId && m.UserId == user.Id, token))
            throw new ConflictException("membership_exists", "El usuario ya pertenece a esta empresa.");
        var membership = TenantMembership.Create(Guid.CreateVersion7(), tenantId, user.Id, clock.GetUtcNow());
        db.Memberships.Add(membership);
        await db.SaveChangesAsync(token);
        return new TenantUserResponse(membership.Id, user.Id, user.Email, user.DisplayName, membership.Status.ToString(), []);
    }, ct);

    public Task SetStatusAsync(Guid membershipId, bool active, CancellationToken ct) => db.InTenantTransactionAsync<bool>(async token =>
    {
        var tenantId = tenant.RequireTenantId();
        var membership = await db.Memberships.SingleOrDefaultAsync(m => m.TenantId == tenantId && m.Id == membershipId, token)
            ?? throw new NotFoundException("Membresía", membershipId);
        var next = active ? MembershipStatus.Active : MembershipStatus.Suspended;
        if (membership.Status == next)
        {
            return true;
        }
        if (!active && await IsLastAdministratorAsync(membership, token))
        {
            throw new DomainException("last_administrator", "No se puede suspender al último administrador de la empresa.");
        }
        membership.SetStatus(next);
        await db.SaveChangesAsync(token);
        return true;
    }, ct);

    public Task<RoleResponse> CreateRoleAsync(SaveRoleRequest request, CancellationToken ct) => db.InTenantTransactionAsync(async token =>
    {
        ValidatePermissions(request.Permissions);
        var tenantId = tenant.RequireTenantId();
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("role_name_required", "Escriba el nombre del rol.");
        if (await db.Roles.AnyAsync(r => r.Name == name, token)) throw new ConflictException("role_name_exists", "Ya existe un rol con ese nombre.");
        var role = Role.Create(Guid.CreateVersion7(), tenantId, name, false);
        db.Roles.Add(role);
        db.RolePermissions.AddRange(request.Permissions.Distinct().Select(code => RolePermission.Create(tenantId, role.Id, code)));
        await db.SaveChangesAsync(token);
        return new RoleResponse(role.Id, role.Name, false, request.Permissions.Distinct().Order().ToArray());
    }, ct);

    public Task<RoleResponse> UpdateRoleAsync(Guid roleId, SaveRoleRequest request, CancellationToken ct) => db.InTenantTransactionAsync(async token =>
    {
        ValidatePermissions(request.Permissions);
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Id == roleId, token) ?? throw new NotFoundException("Rol", roleId);
        if (role.IsSystem)
        {
            throw new DomainException("system_role_immutable", "Los roles del sistema no se pueden modificar.");
        }
        role.Rename(request.Name);
        var old = await db.RolePermissions.Where(p => p.RoleId == roleId).ToListAsync(token);
        var requestedPermissions = request.Permissions.Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var existingPermissions = old.Select(permission => permission.PermissionCode).ToHashSet(StringComparer.Ordinal);
        db.RolePermissions.RemoveRange(old.Where(permission => !requestedPermissions.Contains(permission.PermissionCode)));
        var tenantId = tenant.RequireTenantId();
        db.RolePermissions.AddRange(requestedPermissions.Except(existingPermissions, StringComparer.Ordinal)
            .Select(code => RolePermission.Create(tenantId, roleId, code)));
        await db.SaveChangesAsync(token);
        return new RoleResponse(role.Id, role.Name, role.IsSystem, request.Permissions.Distinct().Order().ToArray());
    }, ct);

    public Task AssignRolesAsync(Guid membershipId, IReadOnlyList<Guid> roleIds, CancellationToken ct) => db.InTenantTransactionAsync<bool>(async token =>
    {
        var tenantId = tenant.RequireTenantId();
        var membership = await db.Memberships.SingleOrDefaultAsync(m => m.TenantId == tenantId && m.Id == membershipId, token)
            ?? throw new NotFoundException("Membresía", membershipId);
        var uniqueIds = roleIds.Distinct().ToArray();
        var roles = await db.Roles.Where(r => uniqueIds.Contains(r.Id)).ToListAsync(token);
        if (roles.Count != uniqueIds.Length)
        {
            throw new DomainException("role_tenant_mismatch", "Uno o más roles no pertenecen a esta empresa.");
        }
        if (membership.Status == MembershipStatus.Active && await IsAdministratorAsync(membership.Id, token)
            && !roles.Any(r => r.IsSystem && r.Name == "Administrador")
            && await CountOtherAdministratorsAsync(membership.Id, token) == 0)
        {
            throw new DomainException("last_administrator", "No se puede quitar el rol del último administrador de la empresa.");
        }
        var old = await db.MembershipRoles.Where(r => r.MembershipId == membershipId).ToListAsync(token);
        var assignedRoleIds = roles.Select(role => role.Id).ToHashSet();
        var existingRoleIds = old.Select(assignment => assignment.RoleId).ToHashSet();
        db.MembershipRoles.RemoveRange(old.Where(assignment => !assignedRoleIds.Contains(assignment.RoleId)));
        db.MembershipRoles.AddRange(roles.Where(role => !existingRoleIds.Contains(role.Id))
            .Select(role => MembershipRole.Create(tenantId, membershipId, role.Id)));
        await db.SaveChangesAsync(token);
        return true;
    }, ct);

    private void ValidatePermissions(IEnumerable<string> permissions)
    {
        var unknown = permissions.Where(p => !_catalog.ContainsKey(p)).Distinct().ToArray();
        if (unknown.Length > 0) throw new DomainException("permission_unknown", $"Permisos desconocidos: {string.Join(", ", unknown)}.");
    }

    private Task<bool> IsAdministratorAsync(Guid membershipId, CancellationToken ct) =>
        (from mr in db.MembershipRoles
         where mr.MembershipId == membershipId
         join r in db.Roles on mr.RoleId equals r.Id
         where r.IsSystem && r.Name == "Administrador"
         select mr).AnyAsync(ct);

    private Task<int> CountOtherAdministratorsAsync(Guid membershipId, CancellationToken ct) =>
        (from m in db.Memberships
         where m.Id != membershipId && m.Status == MembershipStatus.Active
         join mr in db.MembershipRoles on m.Id equals mr.MembershipId
         join r in db.Roles on mr.RoleId equals r.Id
         where r.IsSystem && r.Name == "Administrador"
         select m.Id).Distinct().CountAsync(ct);

    private async Task<bool> IsLastAdministratorAsync(TenantMembership membership, CancellationToken ct) =>
        membership.Status == MembershipStatus.Active && await IsAdministratorAsync(membership.Id, ct)
        && await CountOtherAdministratorsAsync(membership.Id, ct) == 0;
}
