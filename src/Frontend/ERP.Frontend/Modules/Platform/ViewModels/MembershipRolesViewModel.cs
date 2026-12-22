using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Platform.ViewModels;

public sealed partial class MembershipRolesViewModel : ViewModelBase
{
    private readonly ErpApiClient _api;
    public MembershipRolesViewModel(ErpApiClient api, SessionState session, InventoryLiveRefresh? live = null)
    {
        Live = live ?? new();
        _api = api;
        CanManageUsers = session.Can("platform.users.manage");
        CanManageRoles = session.Can("platform.roles.manage");
        _ = LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Recarga la pantalla cuando el servidor avisa por WebSocket que cambió la empresa.</summary>
    public InventoryLiveRefresh Live { get; }

    internal Task RefreshLiveAsync(CancellationToken ct) => ct.IsCancellationRequested ? Task.CompletedTask : LoadCommand.ExecuteAsync(null);

    public bool CanManageUsers { get; }
    public bool CanManageRoles { get; }
    public ObservableCollection<TenantUser> Users { get; } = [];
    public ClientPager<TenantUser> UsersPage => _usersPage ??= new(Users, 15);
    private ClientPager<TenantUser>? _usersPage;
    public ObservableCollection<PlatformRole> Roles { get; } = [];
    public ObservableCollection<PlatformPermission> Permissions { get; } = [];

    /// <summary>Permisos del catálogo agrupados por módulo, para marcarlos con casillas al crear un rol.</summary>
    public ObservableCollection<PermissionGroup> PermissionGroups { get; } = [];

    [ObservableProperty] public partial string Email { get; set; } = string.Empty;
    [ObservableProperty] public partial string RoleName { get; set; } = string.Empty;
    [ObservableProperty] public partial TenantUser? SelectedUser { get; set; }
    [ObservableProperty] public partial PlatformRole? SelectedRole { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        // Primero completar todas las consultas. Si alguna falla (p. ej. sesión sin membresía),
        // conservar lo que ya estaba en pantalla en vez de vaciarlo antes de recibir la respuesta.
        var users = CanManageUsers ? await _api.GetTenantUsersAsync() : [];
        var roles = CanManageRoles ? await _api.GetPlatformRolesAsync() : [];
        var permissions = CanManageRoles ? await _api.GetPlatformPermissionsAsync() : [];

        if (CanManageUsers)
        {
            Users.Clear();
            foreach (var user in users) Users.Add(user);
        }
        if (CanManageRoles)
        {
            Roles.Clear();
            foreach (var role in roles) Roles.Add(role);
            Permissions.Clear();
            foreach (var permission in permissions) Permissions.Add(permission);
            PermissionGroups.Clear();
            foreach (var group in permissions
                         .GroupBy(p => PermissionModules.NameOf(p.Code))
                         .OrderBy(g => PermissionModules.OrderOf(g.Key)))
                PermissionGroups.Add(new PermissionGroup(group.Key,
                    group.OrderBy(p => p.Description, StringComparer.CurrentCulture)
                        .Select(p => new PermissionOption(p.Code, p.Description)).ToList()));
        }
    });

    [RelayCommand]
    private Task InviteAsync() => RunAsync(async () =>
    {
        var user = await _api.InviteTenantUserAsync(new InviteTenantUser(Email.Trim()));
        Users.Add(user);
        Email = string.Empty;
        SuccessMessage = $"Se agregó {user.Email} a esta empresa.";
    });

    [RelayCommand]
    private Task ToggleStatusAsync(TenantUser? user) => RunAsync(async () =>
    {
        if (user is null) return;
        var active = user.Status != "Active";
        await _api.SetMembershipStatusAsync(user.MembershipId, active);
        var index = Users.IndexOf(user);
        Users[index] = user with { Status = active ? "Active" : "Suspended" };
        SuccessMessage = active ? "Membresía reactivada." : "Membresía suspendida.";
    });

    [RelayCommand]
    private Task SaveRoleAsync() => RunAsync(async () =>
    {
        var codes = PermissionGroups.SelectMany(g => g.Options).Where(o => o.IsSelected).Select(o => o.Code).Distinct().ToArray();
        if (string.IsNullOrWhiteSpace(RoleName) || codes.Length == 0)
        {
            ErrorMessage = "Escriba el nombre del rol y marque al menos un permiso.";
            return;
        }

        var role = await _api.SavePlatformRoleAsync(null, new SavePlatformRole(RoleName.Trim(), codes));
        Roles.Add(role);
        RoleName = string.Empty;
        foreach (var option in PermissionGroups.SelectMany(g => g.Options)) option.IsSelected = false;
        SuccessMessage = $"Rol {role.Name} creado.";
    });

    [RelayCommand]
    private Task AssignRoleAsync() => RunAsync(async () =>
    {
        if (SelectedUser is null || SelectedRole is null) return;
        var ids = SelectedUser.RoleIds.Append(SelectedRole.Id).Distinct().ToArray();
        await _api.AssignUserRolesAsync(SelectedUser.MembershipId, ids);
        var updated = SelectedUser with { RoleIds = ids };
        Users[Users.IndexOf(SelectedUser)] = updated;
        SelectedUser = updated;
        SuccessMessage = $"Rol {SelectedRole.Name} asignado.";
    });
}

/// <summary>Un permiso del catálogo que se puede marcar al crear un rol.</summary>
public sealed partial class PermissionOption(string code, string description) : ObservableObject
{
    public string Code { get; } = code;
    public string Description { get; } = description;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>Permisos de un mismo módulo, con atajo para marcarlos o desmarcarlos todos.</summary>
public sealed partial class PermissionGroup(string module, IReadOnlyList<PermissionOption> options) : ObservableObject
{
    public string Module { get; } = module;
    public IReadOnlyList<PermissionOption> Options { get; } = options;

    [RelayCommand]
    private void SelectAll()
    {
        var value = !Options.All(o => o.IsSelected);
        foreach (var option in Options) option.IsSelected = value;
    }
}
