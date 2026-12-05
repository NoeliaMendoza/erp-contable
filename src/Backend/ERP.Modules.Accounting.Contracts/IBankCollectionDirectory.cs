namespace ERP.Modules.Accounting.Contracts;

public sealed record BankCollectionInfo(Guid Id, Guid BankAccountId, Guid JournalEntryId, DateOnly Date, decimal Amount, string Reference);

/// <summary>Cobros contabilizados de la empresa activa para la conciliación bancaria.</summary>
public interface IBankCollectionDirectory
{
    Task<BankCollectionInfo?> FindAsync(Guid collectionId, CancellationToken ct);
    Task<IReadOnlyList<BankCollectionInfo>> FindCandidatesAsync(Guid bankId, decimal amount, DateOnly from, DateOnly to,
        CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, Guid>> FindIdsByJournalAsync(Guid[] journalIds, CancellationToken ct);
}
