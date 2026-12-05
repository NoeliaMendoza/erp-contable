using System.Linq.Expressions;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Sales.Services;

public sealed class BankCollectionDirectory(SalesDbContext db, SharedTenantTransactionContext transaction) : IBankCollectionDirectory
{
    private static readonly Expression<Func<SaleCollection, BankCollectionInfo>> ToInfo = row =>
        new BankCollectionInfo(row.Id, row.BankAccountId, row.JournalEntryId, row.Date, row.Amount, row.Reference);

    public Task<BankCollectionInfo?> FindAsync(Guid collectionId, CancellationToken ct) =>
        db.InTenantTransactionAsync(transaction, token => db.SaleCollections.AsNoTracking()
            .Where(row => row.Id == collectionId).Select(ToInfo).SingleOrDefaultAsync(token), ct);

    public Task<IReadOnlyList<BankCollectionInfo>> FindCandidatesAsync(Guid bankId, decimal amount, DateOnly from, DateOnly to,
        CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<BankCollectionInfo>>(transaction, async token =>
            await db.SaleCollections.AsNoTracking().Where(row => row.BankAccountId == bankId && row.Amount == amount
                && row.Date >= from && row.Date <= to).Select(ToInfo).ToListAsync(token), ct);

    public Task<IReadOnlyDictionary<Guid, Guid>> FindIdsByJournalAsync(Guid[] journalIds, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyDictionary<Guid, Guid>>(transaction, async token =>
            await db.SaleCollections.AsNoTracking().Where(row => journalIds.Contains(row.JournalEntryId))
                .ToDictionaryAsync(row => row.JournalEntryId, row => row.Id, token), ct);
}
