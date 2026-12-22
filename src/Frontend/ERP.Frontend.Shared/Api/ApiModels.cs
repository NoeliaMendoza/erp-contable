namespace ERP.Frontend.Shared.Api;

// Modelos del cliente para /api/v1. Se duplican intencionalmente respecto al backend para que el
// escritorio no dependa de ensamblados del servidor; los cambios de contrato se versionan en la API.

public sealed record MyProfile(Guid UserId, string Email, string DisplayName, IReadOnlyList<Membership> Memberships);

public sealed record Membership(Guid TenantId, string TenantName);

public sealed record CurrentTenant(Guid TenantId, string Name, string Status, IReadOnlyList<string> EnabledFeatures, IReadOnlyList<string> MyPermissions);

public sealed record Branch(Guid Id, string Code, string Name, string? Address, string? City, bool IsActive)
{
    public string StatusLabel => IsActive ? "Activa" : "Inactiva";

    public string StatusActionLabel => IsActive ? "Desactivar" : "Activar";

    public string LocationLabel => string.IsNullOrWhiteSpace(City) ? "Sin ciudad registrada" : City.Trim();
}

public sealed record CreateBranch(string Code, string Name, string? Address, string? City);
public sealed record UpdateTenantSettings(string Name);
public sealed record UpdateTaxpayer(string Ruc, string LegalName, string? TradeName, bool KeepsAccounting, bool IsWithholdingAgent,
    string? SpecialTaxpayerResolution, string? TaxRegimeCode);
public sealed record CreateEstablishment(Guid TaxpayerId, Guid? BranchId, string Code, string Name, string? Address);
public sealed record UpdateEstablishment(Guid? BranchId, string Name, string? Address, bool IsActive);
public sealed record CreateEmissionPoint(Guid EstablishmentId, string Code, string Description);
public sealed record UpdateEmissionPoint(string Description, bool IsActive);
public sealed record AuditEntry(Guid Id, Guid TenantId, Guid? ActorUserId, string? ActorEmail, DateTimeOffset AtUtc, string Action, string? Reference)
{
    private static readonly Dictionary<string, string> Actions = new(StringComparer.Ordinal)
    {
        ["tenant.settings.updated"] = "Cambió los datos de la empresa",
        ["taxpayer.updated"] = "Actualizó el contribuyente (RUC)",
        ["branch.created"] = "Creó una sucursal",
        ["branch.suspended"] = "Desactivó una sucursal",
        ["branch.activated"] = "Activó una sucursal",
        ["establishment.created"] = "Creó un establecimiento SRI",
        ["establishment.updated"] = "Actualizó un establecimiento SRI",
        ["establishment.suspended"] = "Desactivó un establecimiento SRI",
        ["emission_point.created"] = "Creó un punto de emisión",
        ["emission_point.updated"] = "Actualizó un punto de emisión",
        ["emission_point.suspended"] = "Desactivó un punto de emisión",
    };

    /// <summary>Qué se hizo, en español.</summary>
    public string ActionLabel => Actions.TryGetValue(Action, out var label) ? label : Action;

    /// <summary>Fecha y hora en la zona horaria del equipo, no en UTC.</summary>
    public string WhenLabel => AtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.GetCultureInfo("es-EC"));

    public string ActorLabel => string.IsNullOrWhiteSpace(ActorEmail) ? "Sistema" : ActorEmail;

    /// <summary>Acciones conocidas, para el filtro.</summary>
    public static IReadOnlyList<AuditActionOption> KnownActions { get; } =
        [new(null, "Todas las acciones"), .. Actions.Select(a => new AuditActionOption(a.Key, a.Value))];
}

/// <summary>Opción del filtro de acciones de auditoría.</summary>
public sealed record AuditActionOption(string? Code, string Label)
{
    public override string ToString() => Label;
}

public sealed record Taxpayer(
    Guid Id,
    string Ruc,
    string LegalName,
    string? TradeName,
    string Kind,
    bool KeepsAccounting,
    bool IsWithholdingAgent,
    string? SpecialTaxpayerResolution,
    string? TaxRegimeCode,
    DateOnly ValidFrom,
    IReadOnlyList<Establishment> Establishments)
{
    public override string ToString() => $"{LegalName} ({Ruc})";
}

public sealed record Establishment(Guid Id, string Code, string Name, string? Address, Guid? BranchId, bool IsActive,
    IReadOnlyList<EmissionPoint> EmissionPoints)
{
    public override string ToString() => $"{Code} — {Name}";
}

public sealed record EmissionPoint(Guid Id, string Code, string Description, bool IsActive)
{
    public override string ToString() => $"{Code} — {Description}";
}

public sealed record PlatformPermission(string Code, string Module, string Description);

/// <summary>Nombre en español del módulo al que pertenece un permiso, tomado del inicio de su código.</summary>
public static class PermissionModules
{
    private static readonly (string Prefix, string Name)[] Known =
    [
        ("inventory", "Inventario"), ("sales", "Ventas"), ("purchases", "Compras"), ("treasury", "Tesorería"),
        ("accounting", "Contabilidad"), ("payroll", "Nómina"), ("reporting", "Reportes"),
        ("assistant", "Asistente Orvi"), ("platform", "Configuración"),
    ];

    public static string NameOf(string code)
    {
        var prefix = code.Split('.', 2)[0];
        foreach (var (p, name) in Known)
            if (string.Equals(p, prefix, StringComparison.OrdinalIgnoreCase)) return name;
        return prefix.Length == 0 ? "Otros" : char.ToUpperInvariant(prefix[0]) + prefix[1..];
    }

    public static int OrderOf(string name)
    {
        var index = Array.FindIndex(Known, k => k.Name == name);
        return index < 0 ? Known.Length : index;
    }
}
public sealed record PlatformRole(Guid Id, string Name, bool IsSystem, IReadOnlyList<string> Permissions)
{
    /// <summary>Permisos del rol en texto legible: cantidad y módulos que abarca, sin códigos internos.</summary>
    public string PermissionsSummary => Permissions.Count switch
    {
        0 => "Sin permisos",
        _ => $"{(Permissions.Count == 1 ? "1 permiso" : $"{Permissions.Count} permisos")} en {ModulesLabel}",
    };

    /// <summary>Módulos que abarca el rol, en español y en el orden del menú.</summary>
    public string ModulesLabel
    {
        get
        {
            var modules = Permissions.Select(PermissionModules.NameOf).Distinct()
                .OrderBy(PermissionModules.OrderOf).ToList();
            return modules.Count switch
            {
                0 => "ningún módulo",
                1 => modules[0],
                _ => $"{string.Join(", ", modules[..^1])} y {modules[^1]}",
            };
        }
    }

    public override string ToString() => Name;
}

public sealed record TenantUser(Guid MembershipId, Guid UserId, string Email, string DisplayName, string Status, IReadOnlyList<Guid> RoleIds)
{
    public string ActionText => Status == "Active" ? "Suspender acceso" : "Reactivar acceso";

    /// <summary>Estado de la membresía en español para la interfaz.</summary>
    public string StatusText => Status switch
    {
        "Active" => "Activo",
        "Suspended" => "Suspendido",
        _ => Status,
    };

    public override string ToString() => DisplayName;
}
public sealed record InviteTenantUser(string Email);
public sealed record SetMembershipStatus(bool IsActive);
public sealed record SavePlatformRole(string Name, IReadOnlyList<string> Permissions);

/// <summary>Subconjunto de RFC 9457 (ProblemDetails) que devuelve la API.</summary>
public sealed record ProblemDetailsModel(
    string? Title,
    string? Detail,
    int? Status,
    string? Code,
    Dictionary<string, string[]>? Errors);

/// <summary>Página de resultados del contrato CRUD v1 (items, totalCount, page, pageSize).</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 0 : (TotalCount + PageSize - 1) / PageSize;
}
