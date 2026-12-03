using System.Data;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Data;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

/// <summary>Calendario contable en hora local de Ecuador (<c>America/Guayaquil</c>, UTC-5).</summary>
internal static class EcuadorClock
{
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    public static DateOnly Today(TimeProvider time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), EcuadorTimeZone).DateTime);

    public static (DateOnly From, DateOnly To) CurrentMonth(TimeProvider time)
    {
        var today = Today(time);
        return (new DateOnly(today.Year, today.Month, 1),
            new DateOnly(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)));
    }
}

/// <summary>
/// Ejecuta consultas de lectura contable garantizando instantánea MVCC coherente sin alterar
/// <see cref="ERP.Infrastructure.Persistence.DbContextTransactionExtensions"/>: reutiliza la
/// transacción activa o compartida cuando existe, y abre <see cref="IsolationLevel.RepeatableRead"/>
/// cuando se invoca de manera independiente.
/// </summary>
internal static class AccountingSnapshotExtensions
{
    public static async Task<T> InRepeatableSnapshotAsync<T>(
        this AccountingDbContext db,
        SharedTenantTransactionContext sharedTransaction,
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null || sharedTransaction.IsActive)
        {
            return await db.InTenantTransactionAsync(sharedTransaction, operation, cancellationToken);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var result = await operation(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
