using System.Data.Common;
using System.Runtime.CompilerServices;
using ERP.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace ERP.Infrastructure.Persistence;

public interface ITenantCommitSink
{
    Task PublishAsync(Guid tenantId, IReadOnlyCollection<string> areas);
}

public sealed class TenantCommitNotifications(ITenantContext tenant, ITenantCommitSink sink) : DbTransactionInterceptor
{
    // Los DbContext enlistados comparten la transacción Npgsql, aunque sus objetos EF sean distintos.
    private readonly ConditionalWeakTable<DbTransaction, HashSet<string>> _writes = new();

    internal void Mark(DbTransaction transaction, string area) => _writes.GetOrCreateValue(transaction).Add(area);

    internal Task PublishSavedAsync(string area) =>
        tenant.TenantId is { } tenantId ? sink.PublishAsync(tenantId, [area]) : Task.CompletedTask;

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        PublishAsync(transaction).GetAwaiter().GetResult();

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default) => PublishAsync(transaction);

    private async Task PublishAsync(DbTransaction transaction)
    {
        if (_writes.TryGetValue(transaction, out var areas) && _writes.Remove(transaction) && tenant.TenantId is { } tenantId)
        {
            await sink.PublishAsync(tenantId, areas);
        }
    }
}

internal sealed class TenantWriteInterceptor(TenantCommitNotifications commits, string area) : SaveChangesInterceptor
{
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        AfterSaveAsync(eventData, result).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        await AfterSaveAsync(eventData, result);
        return result;
    }

    private Task AfterSaveAsync(SaveChangesCompletedEventData eventData, int result)
    {
        if (result <= 0)
        {
            return Task.CompletedTask;
        }

        if (eventData.Context?.Database.CurrentTransaction is not { } transaction)
        {
            // En SaveChanges sin una transacción externa, EF confirma antes de ejecutar SavedChanges.
            return commits.PublishSavedAsync(area);
        }

        commits.Mark(transaction.GetDbTransaction(), area);
        return Task.CompletedTask;
    }
}
