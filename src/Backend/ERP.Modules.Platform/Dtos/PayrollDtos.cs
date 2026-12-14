using System.Text.Json.Serialization;
using ERP.Modules.Platform.Models;

namespace ERP.Modules.Platform.Dtos;

public sealed record SavePayrollEmployeeRequest(string Identification, string FullName, string Position,
    [property: JsonRequired] DateOnly HireDate, DateOnly? TerminationDate, [property: JsonRequired] decimal MonthlySalary);
public sealed record PayrollEmployeeResponse(Guid Id, string Identification, string FullName, string Position,
    DateOnly HireDate, DateOnly? TerminationDate, decimal MonthlySalary, PayrollEmployeeStatus Status);

public sealed record SavePayrollConceptRequest(string Code, string Name, [property: JsonRequired] PayrollConceptKind Kind,
    string DebitAccountCode, string CreditAccountCode);
public sealed record PayrollConceptResponse(Guid Id, string Code, string Name, PayrollConceptKind Kind,
    string DebitAccountCode, string CreditAccountCode, bool IsActive);

public sealed record SavePayrollParameterVersionRequest([property: JsonRequired] PayrollCalculationMode Mode,
    [property: JsonRequired] decimal Value, decimal? CapAmount, [property: JsonRequired] DateOnly EffectiveFrom,
    DateOnly? EffectiveTo, string Source, [property: JsonRequired] DateOnly SourceDate);
public sealed record PayrollParameterVersionResponse(Guid Id, Guid ConceptId, int Version,
    PayrollCalculationMode Mode, decimal Value, decimal? CapAmount, DateOnly EffectiveFrom,
    DateOnly? EffectiveTo, string Source, DateOnly SourceDate);

public sealed record CreatePayrollNoveltyRequest([property: JsonRequired] Guid EmployeeId,
    [property: JsonRequired] Guid ConceptId, [property: JsonRequired] int Year, [property: JsonRequired] int Month,
    [property: JsonRequired] decimal Quantity, decimal? Amount, string SupportReference);
public sealed record PayrollNoveltyResponse(Guid Id, Guid EmployeeId, string EmployeeName, Guid ConceptId,
    string ConceptCode, string ConceptName, int Year, int Month, decimal Quantity, decimal? Amount,
    string SupportReference, Guid? RecordedBy, DateTimeOffset RecordedAtUtc, bool IsConsumed);

public sealed record PayrollLineResponse(Guid Id, Guid EmployeeId, string EmployeeName, string Identification,
    string ConceptCode, string Description, PayrollConceptKind Kind, decimal BasisAmount, decimal Quantity,
    decimal Amount, string DebitAccountCode, string CreditAccountCode);
public sealed record PayrollEmployeeSlipResponse(Guid EmployeeId, string EmployeeName, string Identification,
    decimal IncomeTotal, decimal DeductionTotal, decimal ProvisionTotal, decimal NetPay,
    IReadOnlyList<PayrollLineResponse> Lines);
public sealed record PayrollRunResponse(Guid Id, int Year, int Month, int Revision, PayrollRunStatus Status,
    DateOnly AccountingDate, Guid? CorrectsRunId, Guid? JournalEntryId, Guid? ReversalJournalEntryId,
    DateTimeOffset CreatedAtUtc, Guid? CreatedBy, DateTimeOffset? PostedAtUtc,
    decimal IncomeTotal, decimal DeductionTotal, decimal ProvisionTotal, decimal NetPay,
    IReadOnlyList<PayrollEmployeeSlipResponse> Employees);
public sealed record PayrollCorrectionAmountRequest([property: JsonRequired] Guid PayrollLineId,
    [property: JsonRequired] decimal Amount);
public sealed record CreatePayrollCorrectionRequest([property: JsonRequired] DateOnly AccountingDate,
    IReadOnlyList<PayrollCorrectionAmountRequest> AdjustedAmounts);
public sealed record GeneratePayrollRunRequest([property: JsonRequired] int Year, [property: JsonRequired] int Month,
    [property: JsonRequired] DateOnly AccountingDate);
public sealed record PayrollObligationResponse(Guid PayrollRunId, int Year, int Month, int Revision,
    Guid EmployeeId, string EmployeeName, string Identification, decimal AmountDue, Guid? JournalEntryId);
