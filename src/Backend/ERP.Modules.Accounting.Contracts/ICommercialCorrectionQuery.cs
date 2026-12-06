namespace ERP.Modules.Accounting.Contracts;

public sealed record CommercialCorrection(Guid JournalId, Guid DocumentId, string SourceModule, DateOnly Date);

public interface ICommercialCorrectionQuery
{
    Task<IReadOnlyList<CommercialCorrection>> ListAsync(DateOnly from, DateOnly through, CancellationToken ct);
}
