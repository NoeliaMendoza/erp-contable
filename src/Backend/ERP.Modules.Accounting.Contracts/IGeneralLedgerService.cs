using ERP.BuildingBlocks.Paging;

namespace ERP.Modules.Accounting.Contracts;

/// <summary>
/// Parámetros para consultar el libro mayor de una cuenta de la empresa activa en un rango
/// inclusivo de fechas contables (<c>[From, To]</c>) (#55).
/// </summary>
public sealed record GeneralLedgerQuery(
    Guid AccountId,
    DateOnly From,
    DateOnly To,
    int Page = 1,
    int PageSize = PageRequest.DefaultPageSize);

/// <summary>
/// Movimiento individual del libro mayor ordenado cronológicamente con saldo acumulado
/// (<see cref="RunningBalance"/>) y trazabilidad completa al asiento y documento de origen.
/// </summary>
public sealed record GeneralLedgerMovement(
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

/// <summary>
/// Libro mayor de una cuenta: saldo anterior (<c>&lt; From</c>), movimientos paginados dentro
/// de <c>[From, To]</c> y saldo final acumulado (<c>&lt;= To</c>), consistente con
/// <see cref="ITrialBalanceService"/>.
/// </summary>
public sealed record GeneralLedgerReport(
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
    PagedResult<GeneralLedgerMovement> Movements);

/// <summary>Contrato público de consulta del libro mayor por cuenta y período (#55).</summary>
public interface IGeneralLedgerService
{
    Task<GeneralLedgerReport> GetAsync(GeneralLedgerQuery query, CancellationToken cancellationToken = default);
    Task<PagedResult<LedgerMatchLine>> FindMatchingLinesAsync(LedgerMatchQuery query, PageRequest page, CancellationToken ct);
    Task<LedgerMatchLine?> FindPostedLineAsync(Guid journalEntryId, int lineNumber, string? accountCode, CancellationToken ct);
}

public sealed record LedgerMatchQuery(string AccountCode, DateOnly Date, decimal Amount, string Reference,
    string ExcludedSourceModule, string ExcludedSourceType);

public sealed record LedgerMatchLine(Guid JournalEntryId, int LineNumber, DateOnly AccountingDate, decimal Amount,
    string Description, string? Memo, string SourceModule, string SourceDocumentType, Guid SourceDocumentId, string AccountCode);
