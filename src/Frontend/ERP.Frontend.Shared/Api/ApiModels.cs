namespace ERP.Frontend.Shared.Api;

// Modelos del cliente para /api/v1. Se duplican intencionalmente respecto al backend para que el
// escritorio no dependa de ensamblados del servidor; los cambios de contrato se versionan en la API.

public sealed record MyProfile(Guid UserId, string Email, string DisplayName, IReadOnlyList<Membership> Memberships);

public sealed record Membership(Guid TenantId, string TenantName);

public sealed record CurrentTenant(Guid TenantId, string Name, string Status, IReadOnlyList<string> EnabledFeatures, IReadOnlyList<string> MyPermissions);

public sealed record Branch(Guid Id, string Code, string Name, string? Address, string? City, bool IsActive);

public sealed record CreateBranch(string Code, string Name, string? Address, string? City);
public sealed record UpdateTenantSettings(string Name);
public sealed record UpdateTaxpayer(string Ruc, string LegalName, string? TradeName, bool KeepsAccounting, bool IsWithholdingAgent,
    string? SpecialTaxpayerResolution, string? TaxRegimeCode);
public sealed record CreateEstablishment(Guid TaxpayerId, Guid? BranchId, string Code, string Name, string? Address);
public sealed record UpdateEstablishment(Guid? BranchId, string Name, string? Address, bool IsActive);
public sealed record CreateEmissionPoint(Guid EstablishmentId, string Code, string Description);
public sealed record UpdateEmissionPoint(string Description, bool IsActive);
public sealed record AuditEntry(Guid Id, Guid TenantId, Guid? ActorUserId, string? ActorEmail, DateTimeOffset AtUtc, string Action, string? Reference);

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
public sealed record PlatformRole(Guid Id, string Name, bool IsSystem, IReadOnlyList<string> Permissions)
{
    /// <summary>Permisos del rol en texto legible: cantidad y códigos separados por coma.</summary>
    public string PermissionsSummary => Permissions.Count switch
    {
        0 => "Sin permisos",
        1 => $"1 permiso: {Permissions[0]}",
        _ => $"{Permissions.Count} permisos: {string.Join(", ", Permissions)}",
    };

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

/// <summary>Datos para crear una cuenta nueva con su empresa.</summary>
public sealed record RegisterAccount(string DisplayName, string Email, string Password, string CompanyName, string Ruc, string? City);

/// <summary>Cuenta y empresa recién creadas.</summary>
public sealed record RegisteredAccount(Guid UserId, Guid TenantId, string Email, string CompanyName);
