using ERP.BuildingBlocks.Domain;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Models;
using ERP.Modules.Platform.Validators;

namespace ERP.UnitTests.Platform;

public sealed class PayrollDomainTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Hire = new(2026, 1, 1);

    [Fact]
    public void Empleado_actualizado_normaliza_datos_y_queda_terminado_con_fecha_de_salida()
    {
        var employee = PayrollEmployee.Create(Tenant, "0102", "Ana", "Analista", Hire, null, 1000m, Now, null);

        employee.Update(" 0103 ", " Ana Pérez ", " Contadora ", Hire, new DateOnly(2026, 6, 30), 1500m);

        Assert.Equal("0103", employee.Identification);
        Assert.Equal("Ana Pérez", employee.FullName);
        Assert.Equal("Contadora", employee.Position);
        Assert.Equal(1500m, employee.MonthlySalary);
        Assert.Equal(PayrollEmployeeStatus.Terminated, employee.Status);
        var ex = Assert.Throws<DomainException>(() => employee.SetActive(true));
        Assert.Equal("payroll_employee_terminated", ex.Code);
    }

    [Fact]
    public void Empleado_activo_puede_inactivarse_y_reactivarse()
    {
        var employee = PayrollEmployee.Create(Tenant, "0102", "Ana", "Analista", Hire, null, 1000m, Now, null);

        employee.SetActive(false);
        Assert.Equal(PayrollEmployeeStatus.Inactive, employee.Status);
        employee.SetActive(true);
        Assert.Equal(PayrollEmployeeStatus.Active, employee.Status);
    }

    [Theory]
    [InlineData(" ", "Ana", "Analista", 1000, "payroll_employee_fields_invalid")]
    [InlineData("0102", "", "Analista", 1000, "payroll_employee_fields_invalid")]
    [InlineData("0102", "Ana", " ", 1000, "payroll_employee_fields_invalid")]
    [InlineData("0102", "Ana", "Analista", 0, "payroll_employee_salary_invalid")]
    [InlineData("0102", "Ana", "Analista", 10.555, "payroll_employee_salary_invalid")]
    public void Empleado_con_datos_invalidos_se_rechaza(string id, string name, string position, double salary, string code)
    {
        var ex = Assert.Throws<DomainException>(() =>
            PayrollEmployee.Create(Tenant, id, name, position, Hire, null, (decimal)salary, Now, null));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Empleado_con_salida_anterior_al_ingreso_se_rechaza()
    {
        var ex = Assert.Throws<DomainException>(() =>
            PayrollEmployee.Create(Tenant, "0102", "Ana", "Analista", Hire, Hire.AddDays(-1), 1000m, Now, null));
        Assert.Equal("payroll_employee_dates_invalid", ex.Code);
    }

    [Fact]
    public void Concepto_se_normaliza_actualiza_y_desactiva()
    {
        var concept = PayrollConcept.Create(Tenant, " bono_1 ", " Bono ", PayrollConceptKind.Income, " 5.1 ", " 2.1 ", Now, null);
        Assert.Equal("BONO_1", concept.Code);
        Assert.True(concept.IsActive);

        concept.Update(" Bono anual ", "5.2", "2.2");
        concept.SetActive(false);

        Assert.Equal("Bono anual", concept.Name);
        Assert.Equal("5.2", concept.DebitAccountCode);
        Assert.Equal("2.2", concept.CreditAccountCode);
        Assert.False(concept.IsActive);
    }

    [Theory]
    [InlineData("BONO 1", "Bono", "5.1", "2.1", "payroll_concept_fields_invalid")]
    [InlineData("BONO", "", "5.1", "2.1", "payroll_concept_fields_invalid")]
    [InlineData("BONO", "Bono", "", "2.1", "payroll_concept_fields_invalid")]
    [InlineData("BONO", "Bono", "5.1", " 5.1 ", "payroll_concept_accounts_equal")]
    public void Concepto_con_datos_invalidos_se_rechaza(string code, string name, string debit, string credit, string expected)
    {
        var ex = Assert.Throws<DomainException>(() =>
            PayrollConcept.Create(Tenant, code, name, PayrollConceptKind.Income, debit, credit, Now, null));
        Assert.Equal(expected, ex.Code);
    }

    [Fact]
    public void Concepto_con_tipo_desconocido_se_rechaza()
    {
        var ex = Assert.Throws<DomainException>(() =>
            PayrollConcept.Create(Tenant, "X", "X", (PayrollConceptKind)99, "5.1", "2.1", Now, null));
        Assert.Equal("payroll_concept_kind_invalid", ex.Code);
    }

    [Fact]
    public void Parametro_valido_conserva_fuente_y_vigencia()
    {
        var version = PayrollParameterVersion.Create(Tenant, Guid.NewGuid(), 1, PayrollCalculationMode.FixedMonthly,
            25m, null, Hire, null, " Fuente documentada ", Hire, Now, null);
        Assert.Equal("Fuente documentada", version.Source);
        Assert.Null(version.EffectiveTo);
    }

    [Theory]
    [InlineData(0, PayrollCalculationMode.FixedMonthly, 1, "fuente")]
    [InlineData(1, PayrollCalculationMode.SalaryPercentage, 1.5, "fuente")]
    [InlineData(1, PayrollCalculationMode.FixedMonthly, -1, "fuente")]
    [InlineData(1, PayrollCalculationMode.FixedMonthly, 1, " ")]
    [InlineData(1, (PayrollCalculationMode)99, 1, "fuente")]
    public void Parametro_invalido_se_rechaza(int number, PayrollCalculationMode mode, double value, string source)
    {
        var ex = Assert.Throws<DomainException>(() => PayrollParameterVersion.Create(Tenant, Guid.NewGuid(), number,
            mode, (decimal)value, null, Hire, null, source, Hire, Now, null));
        Assert.Equal("payroll_parameter_invalid", ex.Code);
    }

    [Fact]
    public void Parametro_con_vigencia_invertida_o_tope_no_positivo_se_rechaza()
    {
        Assert.Throws<DomainException>(() => PayrollParameterVersion.Create(Tenant, Guid.NewGuid(), 1,
            PayrollCalculationMode.FixedMonthly, 1m, null, Hire, Hire.AddDays(-1), "fuente", Hire, Now, null));
        Assert.Throws<DomainException>(() => PayrollParameterVersion.Create(Tenant, Guid.NewGuid(), 1,
            PayrollCalculationMode.FixedMonthly, 1m, 0m, Hire, null, "fuente", Hire, Now, null));
    }

    [Fact]
    public void Novedad_valida_se_puede_consumir()
    {
        var novelty = PayrollNovelty.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), 2026, 1, 1m, 10m, " soporte ", null, Now);
        Assert.Equal("soporte", novelty.SupportReference);
        Assert.False(novelty.IsConsumed);

        novelty.MarkConsumed();

        Assert.True(novelty.IsConsumed);
    }

    [Theory]
    [InlineData(1999, 1, 1, "soporte")]
    [InlineData(2026, 13, 1, "soporte")]
    [InlineData(2026, 1, 0, "soporte")]
    [InlineData(2026, 1, 1, " ")]
    public void Novedad_invalida_se_rechaza(int year, int month, double quantity, string support)
    {
        var ex = Assert.Throws<DomainException>(() => PayrollNovelty.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(),
            year, month, (decimal)quantity, null, support, null, Now));
        Assert.Equal("payroll_novelty_invalid", ex.Code);
    }

    [Fact]
    public void Rol_solo_se_contabiliza_desde_borrador_y_se_corrige_desde_contabilizado()
    {
        var run = PayrollRun.Create(Tenant, 2026, 1, 1, new DateOnly(2026, 1, 31), null, Now, null);
        var corrected = Assert.Throws<DomainException>(() => run.MarkCorrected(Guid.NewGuid()));
        Assert.Equal("payroll_run_not_posted", corrected.Code);

        var journal = Guid.NewGuid();
        run.MarkPosted(journal, Now, null);
        Assert.Equal(PayrollRunStatus.Posted, run.Status);
        Assert.Equal(journal, run.JournalEntryId);
        var again = Assert.Throws<DomainException>(() => run.MarkPosted(Guid.NewGuid(), Now, null));
        Assert.Equal("payroll_run_not_draft", again.Code);
        Assert.Throws<DomainException>(() => run.MarkCorrected(Guid.Empty));

        var reversal = Guid.NewGuid();
        run.MarkCorrected(reversal);
        Assert.Equal(PayrollRunStatus.Corrected, run.Status);
        Assert.Equal(reversal, run.ReversalJournalEntryId);
    }

    [Theory]
    [InlineData(1999, 1, 1)]
    [InlineData(2026, 0, 1)]
    [InlineData(2026, 1, 0)]
    public void Rol_con_periodo_invalido_se_rechaza(int year, int month, int revision)
    {
        var ex = Assert.Throws<DomainException>(() =>
            PayrollRun.Create(Tenant, year, month, revision, new DateOnly(2026, 1, 31), null, Now, null));
        Assert.Equal("payroll_period_invalid", ex.Code);
    }

    [Theory]
    [InlineData("", 10, "5.1", "2.1")]
    [InlineData("BASE", 0, "5.1", "2.1")]
    [InlineData("BASE", 10.123, "5.1", "2.1")]
    [InlineData("BASE", 10, " ", "2.1")]
    [InlineData("BASE", 10, "5.1", "")]
    public void Linea_invalida_se_rechaza(string conceptCode, double amount, string debit, string credit)
    {
        var ex = Assert.Throws<DomainException>(() => PayrollLine.Create(Tenant, Guid.NewGuid(), Guid.NewGuid(), null,
            null, null, conceptCode, "Sueldo", PayrollConceptKind.Income, "Ana", "0102", 10m, 1m, (decimal)amount, debit, credit));
        Assert.Equal("payroll_line_invalid", ex.Code);
    }

    [Fact]
    public void Validador_de_correccion_rechaza_lineas_repetidas_o_vacias()
    {
        var validator = new CreatePayrollCorrectionRequestValidator();
        var line = Guid.NewGuid();

        var repeated = validator.Validate(new CreatePayrollCorrectionRequest(new DateOnly(2026, 1, 31),
            [new PayrollCorrectionAmountRequest(line, 10m), new PayrollCorrectionAmountRequest(line, 20m)]));
        var invalidLine = validator.Validate(new CreatePayrollCorrectionRequest(new DateOnly(2026, 1, 31),
            [new PayrollCorrectionAmountRequest(Guid.Empty, 0m)]));
        var valid = validator.Validate(new CreatePayrollCorrectionRequest(new DateOnly(2026, 1, 31),
            [new PayrollCorrectionAmountRequest(line, 10m)]));

        Assert.False(repeated.IsValid);
        Assert.Equal(2, invalidLine.Errors.Count);
        Assert.True(valid.IsValid);
    }

    [Fact]
    public void Validador_de_generacion_exige_periodo_y_fecha()
    {
        var result = new GeneratePayrollRunRequestValidator().Validate(new GeneratePayrollRunRequest(1999, 13, default));
        Assert.Equal(3, result.Errors.Count);
    }
}
