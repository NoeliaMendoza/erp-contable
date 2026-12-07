using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Platform.Models;

internal sealed record AtsExportEvent(Guid Id, Guid TenantId, Guid? UserId, DateOnly Month, string Ruc,
    string NormativeVersion, string Sha256, DateTimeOffset ExportedAt) : ITenantOwned;
