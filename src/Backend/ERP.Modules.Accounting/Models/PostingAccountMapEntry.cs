using ERP.BuildingBlocks.Tenancy;
using ERP.Modules.Accounting.Contracts;

namespace ERP.Modules.Accounting.Models;

/// <summary>
/// Asignación función contable → cuenta del plan en una empresa (ACC-04, #36).
/// Clave única por empresa y función: una función tiene como máximo una cuenta asignada.
/// Guarda el <see cref="AccountId"/> y no el código, de modo que renombrar o recodificar la cuenta
/// no rompe la configuración. Quitar la asignación borra la fila; los asientos ya contabilizados
/// conservan su propio <c>account_id</c> y <c>account_code</c> y no se ven afectados.
/// </summary>
public sealed class PostingAccountMapEntry : ITenantOwned
{
    private PostingAccountMapEntry()
    {
    }

    public Guid TenantId { get; private set; }

    public PostingAccountFunction Function { get; private set; }

    public Guid AccountId { get; private set; }

    /// <summary>Última vez que se asignó o cambió la cuenta de esta función (D-4: sin historial de versiones).</summary>
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public static PostingAccountMapEntry Create(
        Guid tenantId, PostingAccountFunction function, Guid accountId, DateTimeOffset nowUtc, Guid? userId) =>
        new()
        {
            TenantId = tenantId,
            Function = function,
            AccountId = accountId,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = userId,
        };

    /// <summary>Cambia la cuenta de la función. Solo afecta operaciones nuevas.</summary>
    public void Assign(Guid accountId, DateTimeOffset nowUtc, Guid? userId)
    {
        AccountId = accountId;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = userId;
    }
}
