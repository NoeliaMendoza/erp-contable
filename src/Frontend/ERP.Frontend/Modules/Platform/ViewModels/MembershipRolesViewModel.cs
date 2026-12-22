using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Platform.ViewModels;

/// <summary>Permiso del catálogo que el usuario puede marcar al crear un rol.</summary>
public sealed partial class PermissionOption(PlatformPermission permission) : ObservableObject
{
    public string Code { get; } = permission.Code;
    public string Description { get; } = permission.Description;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>Permisos de un módulo agrupados para elegirlos juntos.</summary>
public sealed class PermissionGroup(string name, IReadOnlyList<PermissionOption> options)
{
    public string Name { get; } = name;
    public IReadOnlyList<PermissionOption> Options { get; } = options;
}

/// <summary>Rol con sus permisos descritos por módulo, sin códigos internos.</summary>
public sealed record RoleRow(PlatformRole Role, string Summary, string Detail)
{
    public string Name => Role.Name;
    public string KindText => Role.IsSystem ? "Rol del sistema" : "Rol de la empresa";
}

public sealed partial class MembershipRolesViewModel : ViewModelBase
{
    private static readonly Dictionary<string, string> ModuleNames = new(StringComparer.Ordinal)
    {
        ["platform"] = "Configuración",
        ["accounting"] = "Contabilidad",
        ["inventory"] = "Inventario",
        ["purchases"] = "Compras",
        ["treasury"] = "Tesorería",
        ["sales"] = "Ventas",
        ["payroll"] = "Nómina",
        ["reporting"] = "Reportes",
        ["assistant"] = "Asistente",
    };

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
    public ObservableCollection<RoleRow> RoleRows { get; } = [];
    public ObservableCollection<PlatformPermission> Permissions { get; } = [];
    public ObservableCollection<PermissionGroup> PermissionGroups { get; } = [];

    [ObservableProperty] public partial string Email { get; set; } = string.Empty;
    [ObservableProperty] public partial string RoleName { get; set; } = string.Empty;
    [ObservableProperty] public partial TenantUser? SelectedUser { get; set; }
    [ObservableProperty] public partial PlatformRole? SelectedRole { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    [ObservableProperty] public partial string? EmailError { get; set; }
    [ObservableProperty] public partial string? RoleNameError { get; set; }
    [ObservableProperty] public partial string? PermissionsError { get; set; }
    [ObservableProperty] public partial string? AssignError { get; set; }

    private bool _usersLoaded;

    /// <summary>Solo se muestra «Aún no hay usuarios» después de la primera carga, no mientras se consulta.</summary>
    public bool IsUserListEmpty => _usersLoaded && Users.Count == 0;
    public int SelectedPermissionCount => PermissionGroups.Sum(g => g.Options.Count(o => o.IsSelected));
    public string SelectedPermissionText => SelectedPermissionCount switch
    {
        0 => "Ningún permiso marcado",
        1 => "1 permiso marcado",
        var n => $"{n} permisos marcados",
    };

    partial void OnEmailChanged(string value) => EmailError = null;
    partial void OnRoleNameChanged(string value) => RoleNameError = null;
    partial void OnSelectedUserChanged(TenantUser? value) => AssignError = null;
    partial void OnSelectedRoleChanged(PlatformRole? value) => AssignError = null;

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
            var selectedUser = SelectedUser?.MembershipId;
            Users.Clear();
            foreach (var user in users) Users.Add(user);
            SelectedUser = Users.FirstOrDefault(u => u.MembershipId == selectedUser);
            _usersLoaded = true;
            OnPropertyChanged(nameof(IsUserListEmpty));
        }
        if (CanManageRoles)
        {
            var selectedRole = SelectedRole?.Id;
            Permissions.Clear();
            foreach (var permission in permissions) Permissions.Add(permission);
            Roles.Clear();
            foreach (var role in roles) Roles.Add(role);
            SelectedRole = Roles.FirstOrDefault(r => r.Id == selectedRole);
            RebuildRoleRows();
            RebuildPermissionGroups();
        }
    });

    [RelayCommand]
    private Task InviteAsync()
    {
        var email = Email.Trim();
        if (email.Length == 0 || !email.Contains('@', StringComparison.Ordinal))
        {
            EmailError = "Escriba el correo de una cuenta registrada, por ejemplo ana.torres@empresa.ec.";
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var user = await _api.InviteTenantUserAsync(new InviteTenantUser(email));
            Users.Add(user);
            OnPropertyChanged(nameof(IsUserListEmpty));
            Email = string.Empty;
            SuccessMessage = $"Se agregó {user.Email} a esta empresa.";
        });
    }

    [RelayCommand]
    private Task ToggleStatusAsync(TenantUser? user) => RunAsync(async () =>
    {
        if (user is null) return;
        var active = user.Status != "Active";
        await _api.SetMembershipStatusAsync(user.MembershipId, active);
        var index = Users.IndexOf(user);
        Users[index] = user with { Status = active ? "Active" : "Suspended" };
        SuccessMessage = active ? "Acceso reactivado." : "Acceso suspendido.";
    });

    [RelayCommand]
    private Task SaveRoleAsync()
    {
        var name = RoleName.Trim();
        var codes = PermissionGroups.SelectMany(g => g.Options).Where(o => o.IsSelected).Select(o => o.Code).Distinct().ToArray();
        RoleNameError = name.Length == 0 ? "Escriba el nombre del rol, por ejemplo «Asistente contable»." : null;
        PermissionsError = codes.Length == 0 ? "Marque al menos un permiso para el rol." : null;
        if (RoleNameError is not null || PermissionsError is not null)
        {
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var role = await _api.SavePlatformRoleAsync(null, new SavePlatformRole(name, codes));
            Roles.Add(role);
            RebuildRoleRows();
            RoleName = string.Empty;
            foreach (var option in PermissionGroups.SelectMany(g => g.Options)) option.IsSelected = false;
            SuccessMessage = $"Rol {role.Name} creado.";
        });
    }

    [RelayCommand]
    private Task AssignRoleAsync()
    {
        if (SelectedUser is null || SelectedRole is null)
        {
            AssignError = "Seleccione el usuario y el rol que desea asignarle.";
            return Task.CompletedTask;
        }
        var user = SelectedUser;
        var selectedRole = SelectedRole;
        return RunAsync(async () =>
        {
            var ids = user.RoleIds.Append(selectedRole.Id).Distinct().ToArray();
            await _api.AssignUserRolesAsync(user.MembershipId, ids);
            var updated = user with { RoleIds = ids };
            Users[Users.IndexOf(user)] = updated;
            SelectedUser = updated;
            SuccessMessage = $"Rol {selectedRole.Name} asignado.";
        });
    }

    private string ModuleOf(string code)
    {
        var module = Permissions.FirstOrDefault(p => p.Code == code)?.Module ?? code.Split('.')[0];
        // Tesorería comparte el módulo de compras en el catálogo, pero el usuario la ve como menú propio.
        if (code.StartsWith("treasury.", StringComparison.Ordinal))
            module = "treasury";
        return ModuleNames.GetValueOrDefault(module, module);
    }

    private string DescriptionOf(string code) => Permissions.FirstOrDefault(p => p.Code == code)?.Description ?? code;

    private void RebuildRoleRows()
    {
        RoleRows.Clear();
        foreach (var role in Roles)
        {
            var modules = role.Permissions.Select(ModuleOf).Distinct().ToList();
            var count = role.Permissions.Count == 1 ? "1 permiso" : $"{role.Permissions.Count} permisos";
            var summary = modules.Count == 0 ? "Sin permisos" : $"{count} en {JoinSpanish(modules)}";
            var detail = string.Join(Environment.NewLine, role.Permissions.Select(DescriptionOf).Order(StringComparer.CurrentCulture));
            RoleRows.Add(new RoleRow(role, summary, detail.Length == 0 ? "Sin permisos" : detail));
        }
    }

    private void RebuildPermissionGroups()
    {
        var marked = PermissionGroups.SelectMany(g => g.Options).Where(o => o.IsSelected).Select(o => o.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var option in PermissionGroups.SelectMany(g => g.Options)) option.PropertyChanged -= OnOptionChanged;
        PermissionGroups.Clear();
        foreach (var group in Permissions.GroupBy(p => ModuleOf(p.Code)).OrderBy(g => g.Key, StringComparer.CurrentCulture))
        {
            var options = group.OrderBy(p => p.Description, StringComparer.CurrentCulture)
                .Select(p => new PermissionOption(p) { IsSelected = marked.Contains(p.Code) }).ToList();
            foreach (var option in options) option.PropertyChanged += OnOptionChanged;
            PermissionGroups.Add(new PermissionGroup(group.Key, options));
        }
        NotifySelection();
    }

    private void OnOptionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PermissionOption.IsSelected))
        {
            PermissionsError = null;
            NotifySelection();
        }
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedPermissionCount));
        OnPropertyChanged(nameof(SelectedPermissionText));
    }

    internal static string JoinSpanish(IReadOnlyList<string> items) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => $"{string.Join(", ", items.Take(items.Count - 1))} y {items[^1]}",
    };
}
