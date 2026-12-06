using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Platform.Models;

/// <summary>Evento de auditoría sin capturar cuerpos de solicitud, credenciales ni valores sensibles.</summary>
public sealed class PlatformAuditEntry : ITenantOwned
{
    private PlatformAuditEntry()
    {
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public DateTimeOffset AtUtc { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string? Reference { get; private set; }

    public static PlatformAuditEntry Create(Guid tenantId, Guid? actorUserId, DateTimeOffset atUtc, string action, string? reference) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ActorUserId = actorUserId,
            AtUtc = atUtc,
            Action = action,
            Reference = reference,
        };
}
