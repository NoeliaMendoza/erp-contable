using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Accounting;

// Espejo del contrato HTTP de asientos manuales; el servidor controla la empresa, el origen
// accounting/manual y la clave de idempotencia a partir de OperationId.

public sealed record CreateManualJournalLinePayload(
    string AccountCode,
    decimal Debit,
    decimal Credit,
    string? Memo,
    Guid? CostCenterId = null);

public sealed record CreateManualJournalEntryPayload(
    Guid OperationId,
    DateOnly AccountingDate,
    string Description,
    IReadOnlyList<CreateManualJournalLinePayload> Lines);

public sealed record ManualJournalEntryResult(
    Guid Id,
    Guid OperationId,
    bool AlreadyProcessed,
    JournalEntryItem Entry);

public sealed class ManualJournalApi(ErpApiClient api)
{
    public Task<ManualJournalEntryResult> CreateAsync(
        CreateManualJournalEntryPayload request, CancellationToken ct = default) =>
        api.SendJsonAsync<ManualJournalEntryResult>(
            HttpMethod.Post, "api/v1/accounting/manual-entries", request, ct);
}
