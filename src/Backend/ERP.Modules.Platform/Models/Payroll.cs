using System.Text.Json.Serialization;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Platform.Models;

// La API los expone como texto ("Income", "Draft"), igual que los demás módulos; también acepta el número al recibirlos.
[JsonConverter(typeof(JsonStringEnumConverter<PayrollEmployeeStatus>))]
public enum PayrollEmployeeStatus { Active, Inactive, Terminated }
[JsonConverter(typeof(JsonStringEnumConverter<PayrollConceptKind>))]
public enum PayrollConceptKind { Income, Deduction, Provision }
[JsonConverter(typeof(JsonStringEnumConverter<PayrollCalculationMode>))]
public enum PayrollCalculationMode { SalaryPercentage, GrossIncomePercentage, FixedMonthly, QuantityRate, ManualAmount }
[JsonConverter(typeof(JsonStringEnumConverter<PayrollRunStatus>))]
public enum PayrollRunStatus { Draft, Posted, Corrected }

/// <summary>Empleado de la empresa activa. Identificación y sueldo solo se exponen a permisos de nómina.</summary>
public sealed class PayrollEmployee : ITenantOwned
{
    private PayrollEmployee() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Identification { get; private set; } = string.Empty;
    public string FullName { get; private set; } = string.Empty;
    public string Position { get; private set; } = string.Empty;
    public DateOnly HireDate { get; private set; }
    public DateOnly? TerminationDate { get; private set; }
    public decimal MonthlySalary { get; private set; }
    public PayrollEmployeeStatus Status { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }

    public static PayrollEmployee Create(Guid tenantId, string identification, string fullName, string position,
        DateOnly hireDate, DateOnly? terminationDate, decimal monthlySalary, DateTimeOffset nowUtc, Guid? actorId)
    {
        Validate(identification, fullName, position, hireDate, terminationDate, monthlySalary);
        return new PayrollEmployee
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Identification = identification.Trim(),
            FullName = fullName.Trim(),
            Position = position.Trim(),
            HireDate = hireDate,
            TerminationDate = terminationDate,
            MonthlySalary = monthlySalary,
            Status = terminationDate.HasValue ? PayrollEmployeeStatus.Terminated : PayrollEmployeeStatus.Active,
            CreatedAtUtc = nowUtc,
            CreatedBy = actorId
        };
    }

    public void Update(string identification, string fullName, string position, DateOnly hireDate,
        DateOnly? terminationDate, decimal monthlySalary)
    {
        Validate(identification, fullName, position, hireDate, terminationDate, monthlySalary);
        Identification = identification.Trim(); FullName = fullName.Trim(); Position = position.Trim();
        HireDate = hireDate; TerminationDate = terminationDate; MonthlySalary = monthlySalary;
        Status = terminationDate.HasValue ? PayrollEmployeeStatus.Terminated : PayrollEmployeeStatus.Active;
    }

    public void SetActive(bool active)
    {
        if (TerminationDate.HasValue && active)
            throw new DomainException("payroll_employee_terminated", "Un empleado con fecha de salida no puede reactivarse sin corregir primero esa fecha.");
        Status = active ? PayrollEmployeeStatus.Active : PayrollEmployeeStatus.Inactive;
    }

    private static void Validate(string identification, string name, string position, DateOnly hireDate,
        DateOnly? terminationDate, decimal salary)
    {
        if (string.IsNullOrWhiteSpace(identification) || identification.Trim().Length > 30
            || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200
            || string.IsNullOrWhiteSpace(position) || position.Trim().Length > 120)
        {
            throw new DomainException("payroll_employee_fields_invalid", "Identificación, nombre y cargo son obligatorios y deben respetar sus longitudes máximas.");
        }
        if (hireDate == default || (terminationDate.HasValue && terminationDate.Value < hireDate))
            throw new DomainException("payroll_employee_dates_invalid", "La fecha de salida no puede ser anterior a la fecha de ingreso.");
        if (salary <= 0m || decimal.Round(salary, 2) != salary)
            throw new DomainException("payroll_employee_salary_invalid", "El sueldo mensual debe ser positivo y tener máximo dos decimales.");
    }
}

/// <summary>Concepto configurable de ingreso, descuento o provisión y sus cuentas del plan empresarial.</summary>
public sealed class PayrollConcept : ITenantOwned
{
    private PayrollConcept() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public PayrollConceptKind Kind { get; private set; }
    public string DebitAccountCode { get; private set; } = string.Empty;
    public string CreditAccountCode { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }

    public static PayrollConcept Create(Guid tenantId, string code, string name, PayrollConceptKind kind,
        string debitAccountCode, string creditAccountCode, DateTimeOffset nowUtc, Guid? actorId)
    {
        Validate(code, name, debitAccountCode, creditAccountCode);
        if (kind is not (PayrollConceptKind.Income or PayrollConceptKind.Deduction or PayrollConceptKind.Provision))
            throw new DomainException("payroll_concept_kind_invalid", "Tipo de concepto no válido.");
        return new PayrollConcept
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Code = code.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            Kind = kind,
            DebitAccountCode = debitAccountCode.Trim(),
            CreditAccountCode = creditAccountCode.Trim(),
            IsActive = true,
            CreatedAtUtc = nowUtc,
            CreatedBy = actorId
        };
    }

    public void Update(string name, string debitAccountCode, string creditAccountCode)
    {
        Validate(Code, name, debitAccountCode, creditAccountCode);
        Name = name.Trim(); DebitAccountCode = debitAccountCode.Trim(); CreditAccountCode = creditAccountCode.Trim();
    }
    public void SetActive(bool active) => IsActive = active;

    private static void Validate(string code, string name, string debit, string credit)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length > 40
            || code.Trim().Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')
            || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120
            || string.IsNullOrWhiteSpace(debit) || debit.Trim().Length > 30
            || string.IsNullOrWhiteSpace(credit) || credit.Trim().Length > 30)
        {
            throw new DomainException("payroll_concept_fields_invalid", "Código, nombre y ambas cuentas contables son obligatorios; use códigos de concepto alfanuméricos, guion o guion bajo.");
        }
        if (string.Equals(debit.Trim(), credit.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new DomainException("payroll_concept_accounts_equal", "Las cuentas del debe y haber del concepto deben ser distintas.");
    }
}

/// <summary>Versión inmutable de una regla laboral. Requiere fuente y fecha para evitar constantes normativas no verificadas.</summary>
public sealed class PayrollParameterVersion : ITenantOwned
{
    private PayrollParameterVersion() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid ConceptId { get; private set; }
    public int Version { get; private set; }
    public PayrollCalculationMode Mode { get; private set; }
    public decimal Value { get; private set; }
    public decimal? CapAmount { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }
    public DateOnly? EffectiveTo { get; private set; }
    public string Source { get; private set; } = string.Empty;
    public DateOnly SourceDate { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }

    public static PayrollParameterVersion Create(Guid tenantId, Guid conceptId, int version, PayrollCalculationMode mode,
        decimal value, decimal? capAmount, DateOnly effectiveFrom, DateOnly? effectiveTo, string source,
        DateOnly sourceDate, DateTimeOffset nowUtc, Guid? actorId)
    {
        if (version < 1 || !Enum.IsDefined(mode) || value < 0m || decimal.Round(value, 4) != value
            || (mode is PayrollCalculationMode.SalaryPercentage or PayrollCalculationMode.GrossIncomePercentage && value > 1m)
            || (capAmount.HasValue && (capAmount.Value <= 0m || decimal.Round(capAmount.Value, 2) != capAmount.Value))
            || effectiveFrom == default || (effectiveTo.HasValue && effectiveTo < effectiveFrom)
            || string.IsNullOrWhiteSpace(source) || source.Trim().Length > 500 || sourceDate == default)
        {
            throw new DomainException("payroll_parameter_invalid", "Revise versión, método, valor, tope, vigencia, fuente y fecha de fuente.");
        }
        return new PayrollParameterVersion
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ConceptId = conceptId,
            Version = version,
            Mode = mode,
            Value = value,
            CapAmount = capAmount,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = effectiveTo,
            Source = source.Trim(),
            SourceDate = sourceDate,
            CreatedAtUtc = nowUtc,
            CreatedBy = actorId
        };
    }
}

/// <summary>Novedad registrada por un usuario para un empleado, concepto y período.</summary>
public sealed class PayrollNovelty : ITenantOwned
{
    private PayrollNovelty() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid EmployeeId { get; private set; }
    public Guid ConceptId { get; private set; }
    public int Year { get; private set; }
    public int Month { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal? Amount { get; private set; }
    public string? SupportReference { get; private set; }
    public Guid? RecordedBy { get; private set; }
    public DateTimeOffset RecordedAtUtc { get; private set; }
    public bool IsConsumed { get; private set; }

    public static PayrollNovelty Create(Guid tenantId, Guid employeeId, Guid conceptId, int year, int month,
        decimal quantity, decimal? amount, string? supportReference, Guid? actorId, DateTimeOffset nowUtc)
    {
        if (employeeId == Guid.Empty || conceptId == Guid.Empty || year is < 2000 or > 2100 || month is < 1 or > 12
            || quantity <= 0m || decimal.Round(quantity, 4) != quantity
            || (amount.HasValue && (amount.Value <= 0m || decimal.Round(amount.Value, 2) != amount.Value))
            || (string.IsNullOrWhiteSpace(supportReference) || supportReference.Trim().Length > 300))
        {
            throw new DomainException("payroll_novelty_invalid", "La novedad requiere empleado, concepto, período, cantidad positiva, soporte y un importe positivo opcional.");
        }
        return new PayrollNovelty
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            EmployeeId = employeeId,
            ConceptId = conceptId,
            Year = year,
            Month = month,
            Quantity = quantity,
            Amount = amount,
            SupportReference = supportReference.Trim(),
            RecordedBy = actorId,
            RecordedAtUtc = nowUtc
        };
    }

    public void MarkConsumed() => IsConsumed = true;
}

/// <summary>Rol mensual preliminar o contabilizado. Lo contabilizado solo cambia mediante corrección enlazada.</summary>
public sealed class PayrollRun : ITenantOwned
{
    private PayrollRun() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public int Year { get; private set; }
    public int Month { get; private set; }
    public int Revision { get; private set; }
    public PayrollRunStatus Status { get; private set; }
    public DateOnly AccountingDate { get; private set; }
    public Guid? CorrectsRunId { get; private set; }
    public Guid? JournalEntryId { get; private set; }
    public Guid? ReversalJournalEntryId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTimeOffset? PostedAtUtc { get; private set; }
    public Guid? PostedBy { get; private set; }

    public static PayrollRun Create(Guid tenantId, int year, int month, int revision, DateOnly accountingDate,
        Guid? correctsRunId, DateTimeOffset nowUtc, Guid? actorId)
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12 || revision < 1 || accountingDate == default)
            throw new DomainException("payroll_period_invalid", "Período o fecha contable no válidos.");
        return new PayrollRun
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Year = year,
            Month = month,
            Revision = revision,
            Status = PayrollRunStatus.Draft,
            AccountingDate = accountingDate,
            CorrectsRunId = correctsRunId,
            CreatedAtUtc = nowUtc,
            CreatedBy = actorId
        };
    }

    public void MarkPosted(Guid journalEntryId, DateTimeOffset nowUtc, Guid? actorId)
    {
        if (Status != PayrollRunStatus.Draft || journalEntryId == Guid.Empty)
            throw new DomainException("payroll_run_not_draft", "Solo se puede contabilizar un rol preliminar.");
        Status = PayrollRunStatus.Posted; JournalEntryId = journalEntryId; PostedAtUtc = nowUtc; PostedBy = actorId;
    }

    public void MarkCorrected(Guid reversalEntryId)
    {
        if (Status != PayrollRunStatus.Posted || reversalEntryId == Guid.Empty)
            throw new DomainException("payroll_run_not_posted", "Solo se puede corregir un rol contabilizado.");
        Status = PayrollRunStatus.Corrected; ReversalJournalEntryId = reversalEntryId;
    }
}

/// <summary>Desglose inmutable y autocontenido del cálculo de un empleado dentro del rol.</summary>
public sealed class PayrollLine : ITenantOwned
{
    private PayrollLine() { }
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid PayrollRunId { get; private set; }
    public Guid EmployeeId { get; private set; }
    public Guid? ConceptId { get; private set; }
    public Guid? ParameterVersionId { get; private set; }
    public Guid? NoveltyId { get; private set; }
    public string EmployeeName { get; private set; } = string.Empty;
    public string EmployeeIdentification { get; private set; } = string.Empty;
    public string ConceptCode { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public PayrollConceptKind Kind { get; private set; }
    public decimal BasisAmount { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal Amount { get; private set; }
    public string DebitAccountCode { get; private set; } = string.Empty;
    public string CreditAccountCode { get; private set; } = string.Empty;

    public static PayrollLine Create(Guid tenantId, Guid runId, Guid employeeId, Guid? conceptId,
        Guid? parameterVersionId, Guid? noveltyId, string conceptCode, string description, PayrollConceptKind kind,
        string employeeName, string employeeIdentification, decimal basis, decimal quantity, decimal amount,
        string debit, string credit)
    {
        if (runId == Guid.Empty || employeeId == Guid.Empty || string.IsNullOrWhiteSpace(conceptCode)
            || string.IsNullOrWhiteSpace(description) || amount <= 0m || decimal.Round(amount, 2) != amount
            || string.IsNullOrWhiteSpace(debit) || string.IsNullOrWhiteSpace(credit))
        {
            throw new DomainException("payroll_line_invalid", "El detalle de nómina requiere concepto, empleado, importe positivo y cuentas configuradas.");
        }
        return new PayrollLine
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            PayrollRunId = runId,
            EmployeeId = employeeId,
            ConceptId = conceptId,
            ParameterVersionId = parameterVersionId,
            NoveltyId = noveltyId,
            EmployeeName = employeeName.Trim(),
            EmployeeIdentification = employeeIdentification.Trim(),
            ConceptCode = conceptCode.Trim(),
            Description = description.Trim(),
            Kind = kind,
            BasisAmount = basis,
            Quantity = quantity,
            Amount = amount,
            DebitAccountCode = debit.Trim(),
            CreditAccountCode = credit.Trim()
        };
    }
}
