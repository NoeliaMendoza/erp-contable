using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Accounting.Models;

/// <summary>Transiciones auditables del período contable.</summary>
public enum AccountingPeriodAction
{
    Created,
    Closed,
    Reopened,
}

/// <summary>
/// Historial de un período: una fila por transición, con empresa, usuario del contexto confiable,
/// instante UTC y motivo. Noe pidió historial completo, así que la última transición de la fila del
/// período es solo un atajo de lectura; la verdad auditable está aquí.
/// </summary>
/// <remarks>
/// Los eventos se escriben en la <b>misma transacción</b> que la transición, de modo que no puede
/// existir un cierre sin su evento ni un evento sin su cierre.
/// </remarks>
public sealed class AccountingPeriodEvent : ITenantOwned
{
    private AccountingPeriodEvent()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid PeriodId { get; private set; }

    public AccountingPeriodAction Action { get; private set; }

    /// <summary>Motivo registrado; obligatorio en la reapertura, opcional en el resto.</summary>
    public string? Reason { get; private set; }

    /// <summary>Instante del hecho: aquí sí es UTC, no una fecha contable.</summary>
    public DateTimeOffset AtUtc { get; private set; }

    public Guid? ByUser { get; private set; }

    public static AccountingPeriodEvent Create(
        Guid tenantId, Guid periodId, AccountingPeriodAction action, string? reason, DateTimeOffset nowUtc, Guid? userId) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PeriodId = periodId,
            Action = action,
            Reason = reason,
            AtUtc = nowUtc,
            ByUser = userId,
        };
}
