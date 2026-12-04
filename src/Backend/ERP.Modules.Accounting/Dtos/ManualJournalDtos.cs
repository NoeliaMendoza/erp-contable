using System.Diagnostics.CodeAnalysis;

namespace ERP.Modules.Accounting.Dtos;

/// <summary>Línea propuesta para contabilizar un asiento manual.</summary>
public sealed record CreateManualJournalLineRequest
{
    [SetsRequiredMembers]
    public CreateManualJournalLineRequest(string accountCode, decimal debit, decimal credit, string? memo = null, Guid? costCenterId = null)
    {
        AccountCode = accountCode;
        Debit = debit;
        Credit = credit;
        Memo = memo;
        CostCenterId = costCenterId;
    }

    public required string AccountCode { get; init; }

    public required decimal Debit { get; init; }

    public required decimal Credit { get; init; }

    public string? Memo { get; init; }
    public Guid? CostCenterId { get; init; }
}

/// <summary>
/// Solicitud HTTP para contabilizar un asiento manual en la empresa activa (#36).
/// El servidor fija la empresa activa desde la sesión, el origen <c>accounting / manual</c>
/// y la clave de idempotencia derivada de <see cref="OperationId"/>; el cliente nunca elige
/// empresa ni puede suplantar documentos de otros módulos.
/// </summary>
public sealed record CreateManualJournalEntryRequest
{
    [SetsRequiredMembers]
    public CreateManualJournalEntryRequest(
        Guid operationId,
        DateOnly accountingDate,
        string description,
        IReadOnlyList<CreateManualJournalLineRequest> lines)
    {
        OperationId = operationId;
        AccountingDate = accountingDate;
        Description = description;
        Lines = lines;
    }

    public required Guid OperationId { get; init; }

    public required DateOnly AccountingDate { get; init; }

    public required string Description { get; init; }

    public required IReadOnlyList<CreateManualJournalLineRequest> Lines { get; init; }
}

/// <summary>Resultado HTTP de contabilizar o reintentar un asiento manual.</summary>
public sealed record ManualJournalEntryResponse(
    Guid Id,
    Guid OperationId,
    bool AlreadyProcessed,
    JournalEntryResponse Entry);
