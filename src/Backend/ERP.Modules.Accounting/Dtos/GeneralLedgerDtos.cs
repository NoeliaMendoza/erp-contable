using ERP.BuildingBlocks.Paging;

namespace ERP.Modules.Accounting.Dtos;

/// <summary>Movimiento paginado del libro mayor con saldo acumulado y trazabilidad al origen (#55).</summary>
public sealed record GeneralLedgerMovementResponse(
    Guid JournalEntryId,
    DateOnly AccountingDate,
    DateTimeOffset PostedAtUtc,
    string Description,
    string Status,
    string SourceModule,
    string SourceDocumentType,
    Guid SourceDocumentId,
    int LineNumber,
    decimal Debit,
    decimal Credit,
    string? Memo,
    decimal RunningBalance);

/// <summary>Respuesta HTTP del libro mayor de una cuenta de la empresa activa (#55).</summary>
public sealed record GeneralLedgerResponse(
    Guid AccountId,
    string Code,
    string Name,
    string Kind,
    string NormalBalance,
    bool AllowsPosting,
    bool IsActive,
    DateOnly From,
    DateOnly To,
    decimal OpeningDebit,
    decimal OpeningCredit,
    decimal OpeningBalance,
    decimal PeriodDebit,
    decimal PeriodCredit,
    decimal ClosingDebit,
    decimal ClosingCredit,
    decimal ClosingBalance,
    PagedResult<GeneralLedgerMovementResponse> Movements);
