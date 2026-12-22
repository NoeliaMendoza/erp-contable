using System.Text.Json.Serialization;

namespace ERP.Modules.Platform.Dtos;

// DTOs públicos v1. Nunca se devuelven entidades EF. Cambios incompatibles requieren /api/v2.

public sealed record MyProfileResponse(Guid UserId, string Email, string DisplayName, IReadOnlyList<MembershipResponse> Memberships);

public sealed record MembershipResponse(Guid TenantId, string TenantName);

public sealed record CurrentTenantResponse(
    Guid TenantId,
    string Name,
    string Status,
    IReadOnlyList<string> EnabledFeatures,
    IReadOnlyList<string> MyPermissions);

public sealed record UpdateTenantSettingsRequest(string Name);

public sealed record BranchResponse(Guid Id, string Code, string Name, string? Address, string? City, bool IsActive);

public sealed record CreateBranchRequest(string Code, string Name, string? Address, string? City);
public sealed record SetBranchStatusRequest([property: JsonRequired] bool IsActive);

public sealed record TaxpayerResponse(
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
    IReadOnlyList<EstablishmentResponse> Establishments);

public sealed record UpdateTaxpayerRequest(string Ruc, string LegalName, string? TradeName, [property: JsonRequired] bool KeepsAccounting,
    [property: JsonRequired] bool IsWithholdingAgent, string? SpecialTaxpayerResolution, string? TaxRegimeCode);
public sealed record UpdateEstablishmentRequest(Guid? BranchId, string Name, string? Address,
    [property: JsonRequired] bool IsActive);
public sealed record CreateEstablishmentRequest([property: JsonRequired] Guid TaxpayerId, Guid? BranchId, string Code, string Name, string? Address);
public sealed record UpdateEmissionPointRequest(string Description, [property: JsonRequired] bool IsActive);
public sealed record CreateEmissionPointRequest([property: JsonRequired] Guid EstablishmentId, string Code, string Description);

public sealed record EstablishmentResponse(Guid Id, string Code, string Name, string? Address, Guid? BranchId, bool IsActive,
    IReadOnlyList<EmissionPointResponse> EmissionPoints);

public sealed record EmissionPointResponse(Guid Id, string Code, string Description, bool IsActive);

public sealed record AuditEntryResponse(Guid Id, Guid TenantId, Guid? ActorUserId, string? ActorEmail,
    DateTimeOffset AtUtc, string Action, string? Reference);

public sealed record PlatformPermissionResponse(string Code, string Module, string Description);
public sealed record RoleResponse(Guid Id, string Name, bool IsSystem, IReadOnlyList<string> Permissions);
public sealed record TenantUserResponse(Guid MembershipId, Guid UserId, string Email, string DisplayName, string Status, IReadOnlyList<Guid> RoleIds);
public sealed record InviteUserRequest(string Email);
public sealed record SetMembershipStatusRequest([property: JsonRequired] bool IsActive);
public sealed record SaveRoleRequest(string Name, IReadOnlyList<string> Permissions);
public sealed record AssignRolesRequest(IReadOnlyList<Guid> RoleIds);
