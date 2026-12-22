using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Payroll;

public sealed record PayrollEmployee(Guid Id, string Identification, string FullName, string Position,
    DateOnly HireDate, DateOnly? TerminationDate, decimal MonthlySalary, string Status);
public sealed record PayrollConcept(Guid Id, string Code, string Name, string Kind, string DebitAccountCode, string CreditAccountCode, bool IsActive);
public sealed record PayrollLine(Guid Id, Guid EmployeeId, string EmployeeName, string Identification,
    string ConceptCode, string Description, string Kind, decimal BasisAmount, decimal Quantity,
    decimal Amount, string DebitAccountCode, string CreditAccountCode)
{
    /// <summary>Tipo de línea en español para el desglose del rol.</summary>
    public string KindText => Kind switch
    {
        "Income" => "Ingreso",
        "Deduction" => "Descuento",
        "Provision" => "Provisión",
        _ => Kind,
    };
}
public sealed record PayrollSlip(Guid EmployeeId, string EmployeeName, string Identification,
    decimal IncomeTotal, decimal DeductionTotal, decimal ProvisionTotal, decimal NetPay, IReadOnlyList<PayrollLine> Lines);
public sealed record PayrollRun(Guid Id, int Year, int Month, int Revision, string Status,
    DateOnly AccountingDate, Guid? CorrectsRunId, Guid? JournalEntryId, Guid? ReversalJournalEntryId,
    DateTimeOffset CreatedAtUtc, Guid? CreatedBy, DateTimeOffset? PostedAtUtc,
    decimal IncomeTotal, decimal DeductionTotal, decimal ProvisionTotal, decimal NetPay, IReadOnlyList<PayrollSlip> Employees)
{
    /// <summary>Estado del rol en español.</summary>
    public string StatusText => Status switch
    {
        "Draft" => "Borrador",
        "Posted" => "Contabilizado",
        "Corrected" => "Corregido",
        _ => Status,
    };

    /// <summary>Período y revisión, por ejemplo «12/2026 · revisión 1».</summary>
    public string PeriodText => $"{Month:00}/{Year} · revisión {Revision}";
}
public sealed record PayrollNovelty(Guid Id, Guid EmployeeId, string EmployeeName, Guid ConceptId,
    string ConceptCode, string ConceptName, int Year, int Month, decimal Quantity, decimal? Amount,
    string SupportReference, Guid? RecordedBy, DateTimeOffset RecordedAtUtc, bool IsConsumed);
public sealed record PayrollObligation(Guid PayrollRunId, int Year, int Month, int Revision,
    Guid EmployeeId, string EmployeeName, string Identification, decimal AmountDue, Guid? JournalEntryId);
public sealed record CreatePayrollNovelty(Guid EmployeeId, Guid ConceptId, int Year, int Month,
    decimal Quantity, decimal? Amount, string SupportReference);
public sealed record GeneratePayrollRun(int Year, int Month, DateOnly AccountingDate);

public sealed class PayrollApi(ErpApiClient api)
{
    public Task<IReadOnlyList<PayrollEmployee>> EmployeesAsync() => api.GetAsync<IReadOnlyList<PayrollEmployee>>("api/v1/payroll/employees");
    public Task<IReadOnlyList<PayrollConcept>> ConceptsAsync() => api.GetAsync<IReadOnlyList<PayrollConcept>>("api/v1/payroll/concepts");
    public Task<IReadOnlyList<PayrollNovelty>> NoveltiesAsync(int year, int month) => api.GetAsync<IReadOnlyList<PayrollNovelty>>($"api/v1/payroll/novelties?year={year}&month={month}");
    public Task<IReadOnlyList<PayrollRun>> RunsAsync(int year, int month) => api.GetAsync<IReadOnlyList<PayrollRun>>($"api/v1/payroll/runs?year={year}&month={month}");
    public Task<IReadOnlyList<PayrollObligation>> ObligationsAsync(int year, int month) => api.GetAsync<IReadOnlyList<PayrollObligation>>($"api/v1/payroll/obligations?year={year}&month={month}");
    public Task<PayrollNovelty> CreateNoveltyAsync(CreatePayrollNovelty request) => api.SendJsonAsync<PayrollNovelty>(HttpMethod.Post, "api/v1/payroll/novelties", request);
    public Task<PayrollRun> GenerateAsync(GeneratePayrollRun request) => api.SendJsonAsync<PayrollRun>(HttpMethod.Post, "api/v1/payroll/runs/generate", request);
    public Task<PayrollRun> PostAsync(Guid id) => api.SendJsonAsync<PayrollRun>(HttpMethod.Post, $"api/v1/payroll/runs/{id}/post", new { });
}
