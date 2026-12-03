using ERP.Modules.Accounting.Data;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

/// <summary>
/// Las contabilizaciones comparten el bloqueo mensual; escribir presupuestos lo exige exclusivo.
/// Así la comprobación «sin ejecución» no puede cruzarse con un asiento concurrente.
/// Se toma después del bloqueo compartido del período en ambos caminos.
/// </summary>
internal static class BudgetMonthLock
{
    public static Task AcquireAsync(AccountingDbContext db, Guid tenantId, DateOnly date, bool exclusive, CancellationToken ct)
    {
        var key = $"accounting_budget:{tenantId:D}:{date.Year:D4}-{date.Month:D2}";
        return exclusive
            ? db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct)
            : db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 0))", ct);
    }
}
