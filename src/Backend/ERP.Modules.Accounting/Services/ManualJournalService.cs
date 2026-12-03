using ERP.BuildingBlocks.Domain;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;

namespace ERP.Modules.Accounting.Services;

/// <summary>
/// Caso de uso de contabilización de asientos manuales (#36). Reutiliza
/// <see cref="IAccountingPostingService.PostAsync"/> garantizando partida doble, cuentas activas
/// que admiten movimientos, período abierto e idempotencia, manteniendo en el servidor la empresa
/// y el origen <c>accounting / manual</c>.
/// </summary>
public sealed class ManualJournalService(
    IAccountingPostingService postingService,
    JournalService journalService)
{
    public const string SourceModule = "accounting";
    public const string SourceDocumentType = "manual";

    public static string BuildIdempotencyKey(Guid operationId) => $"accounting:manual:{operationId:D}";

    public async Task<ManualJournalEntryResponse> CreateAsync(
        CreateManualJournalEntryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.OperationId == Guid.Empty)
        {
            throw new DomainException("manual_entry_operation_required",
                "Indique el identificador único de la operación manual.");
        }

        if (request.Lines is null)
        {
            throw new DomainException("journal_min_lines", "Un asiento requiere al menos dos líneas.");
        }

        if (request.Lines.Any(l => l is null))
        {
            throw new DomainException("journal_line_invalid", "Todas las líneas del asiento manual deben ser válidas.");
        }

        var lines = request.Lines
            .Select(l => new PostingLine(l.AccountCode, l.Debit, l.Credit, l.Memo, l.CostCenterId))
            .ToArray();

        var postingRequest = new PostingRequest(
            BuildIdempotencyKey(request.OperationId),
            SourceModule,
            SourceDocumentType,
            request.OperationId,
            request.AccountingDate,
            request.Description,
            lines);

        var result = await postingService.PostAsync(postingRequest, cancellationToken);
        var entry = await journalService.GetAsync(result.JournalEntryId, cancellationToken);
        return new ManualJournalEntryResponse(entry.Id, request.OperationId, result.AlreadyProcessed, entry);
    }
}
