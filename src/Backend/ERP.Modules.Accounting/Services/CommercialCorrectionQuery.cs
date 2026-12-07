using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

internal sealed class CommercialCorrectionQuery(AccountingDbContext db) : ICommercialCorrectionQuery
{
    public Task<IReadOnlyList<CommercialCorrection>> ListAsync(DateOnly from, DateOnly through, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<CommercialCorrection>>(async token =>
        {
            var postedCorrections = db.JournalEntries.AsNoTracking().Where(row => row.SourceModule == "accounting"
                && row.Status == JournalEntryStatus.Posted && row.AccountingDate >= from && row.AccountingDate <= through);
            var commercialEntries = db.JournalEntries.AsNoTracking().Where(row =>
                (row.SourceModule == "purchases" && row.SourceDocumentType == "receipt")
                || (row.SourceModule == "sales" && row.SourceDocumentType == "sale"));
            return await postedCorrections.Join(commercialEntries, row => row.SourceDocumentId, row => row.Id,
                    (correction, original) => new { Correction = correction, Original = original })
                .Where(row => row.Correction.SourceDocumentType == "reversal"
                    || (row.Original.SourceModule == "purchases" && row.Correction.SourceDocumentType == "partial-reversal"))
                .Select(row => new CommercialCorrection(row.Correction.Id, row.Original.SourceDocumentId,
                    row.Original.SourceModule, row.Correction.AccountingDate))
                .ToArrayAsync(token);
        }, ct);
}
