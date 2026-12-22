using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Models;
using ERP.Tributario.Identification;
using FluentValidation;

namespace ERP.Modules.Platform.Validators;

// Cada regla lleva el nombre del campo como lo ve el usuario: los mensajes no muestran nombres internos.
// En FluentValidation, WithMessage solo afecta a la condición anterior; por eso se repite en cada una.
internal static class PayrollMessages
{
    internal const string Salary = "El sueldo mensual debe ser mayor que 0 y tener hasta dos decimales.";
    internal const string Value = "El valor no puede ser negativo y admite hasta cuatro decimales.";
    internal const string Cap = "El tope debe ser mayor que 0 y tener hasta dos decimales.";
    internal const string Source = "Indique la norma o documento que respalda el parámetro (hasta 500 caracteres).";
    internal const string Quantity = "La cantidad debe ser mayor que 0, por ejemplo 6 horas, con hasta cuatro decimales.";
    internal const string Amount = "El importe debe ser mayor que 0 y tener hasta dos decimales, o dejarse vacío para calcularlo.";
    internal const string Support = "Indique el documento de respaldo, por ejemplo «Hoja de horas de diciembre» (hasta 300 caracteres).";
    internal const string NewAmount = "El nuevo importe debe ser mayor que 0 y tener hasta dos decimales.";
}
public sealed class SavePayrollEmployeeRequestValidator : AbstractValidator<SavePayrollEmployeeRequest>
{
    public SavePayrollEmployeeRequestValidator()
    {
        RuleFor(x => x.Identification)
            .Must(identification => EcuadorIdValidator.ValidateCedula(identification).IsValid)
            .WithName("Identificación")
            .WithMessage("'Identificación' debe ser una cédula ecuatoriana válida.");
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200).WithName("Nombre completo");
        RuleFor(x => x.Position).NotEmpty().MaximumLength(120).WithName("Cargo");
        RuleFor(x => x.HireDate).NotEmpty().WithName("Fecha de ingreso");
        RuleFor(x => x.TerminationDate).Must((request, end) => !end.HasValue || end.Value >= request.HireDate)
            .WithMessage("La fecha de salida no puede ser anterior al ingreso.");
        RuleFor(x => x.MonthlySalary).GreaterThan(0).WithMessage(PayrollMessages.Salary).PrecisionScale(18, 2, false).WithName("Sueldo mensual")
            .WithMessage(PayrollMessages.Salary);
    }
}

public sealed class SavePayrollConceptRequestValidator : AbstractValidator<SavePayrollConceptRequest>
{
    public SavePayrollConceptRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().WithName("Código").MaximumLength(40).Matches("^[A-Za-z0-9_-]+$")
            .WithMessage("El código solo admite letras, números, guiones y guiones bajos.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120).WithName("Nombre");
        RuleFor(x => x.Kind).IsInEnum().WithMessage("Seleccione si el concepto es ingreso, descuento o provisión.");
        RuleFor(x => x.DebitAccountCode).NotEmpty().MaximumLength(30).WithName("Cuenta del debe");
        RuleFor(x => x.CreditAccountCode).NotEmpty().MaximumLength(30).WithName("Cuenta del haber")
            .NotEqual(x => x.DebitAccountCode).WithMessage("Las cuentas del debe y haber deben ser distintas.");
    }
}

public sealed class SavePayrollParameterVersionRequestValidator : AbstractValidator<SavePayrollParameterVersionRequest>
{
    public SavePayrollParameterVersionRequestValidator()
    {
        RuleFor(x => x.Mode).IsInEnum().WithMessage("Seleccione el método de cálculo.");
        RuleFor(x => x.Value).GreaterThanOrEqualTo(0).WithMessage(PayrollMessages.Value).PrecisionScale(18, 4, false).WithName("Valor")
            .WithMessage(PayrollMessages.Value);
        RuleFor(x => x.Value).LessThanOrEqualTo(1)
            .When(x => x.Mode is PayrollCalculationMode.SalaryPercentage or PayrollCalculationMode.GrossIncomePercentage)
            .WithMessage("Un porcentaje se escribe como fracción: 9,45 % es 0.0945.");
        RuleFor(x => x.CapAmount).GreaterThan(0).WithName("Tope").WithMessage(PayrollMessages.Cap).PrecisionScale(18, 2, false).When(x => x.CapAmount.HasValue)
            .WithMessage(PayrollMessages.Cap);
        RuleFor(x => x.EffectiveFrom).NotEmpty().WithName("Vigente desde");
        RuleFor(x => x.EffectiveTo).Must((request, end) => !end.HasValue || end.Value >= request.EffectiveFrom)
            .WithMessage("La vigencia final no puede ser anterior a la inicial.");
        RuleFor(x => x.Source).NotEmpty().WithMessage(PayrollMessages.Source).MaximumLength(500).WithName("Fuente legal")
            .WithMessage(PayrollMessages.Source);
        RuleFor(x => x.SourceDate).NotEmpty().WithName("Fecha de la fuente");
    }
}

public sealed class CreatePayrollNoveltyRequestValidator : AbstractValidator<CreatePayrollNoveltyRequest>
{
    public CreatePayrollNoveltyRequestValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty().WithMessage("Seleccione el empleado.");
        RuleFor(x => x.ConceptId).NotEmpty().WithMessage("Seleccione el concepto.");
        RuleFor(x => x.Year).InclusiveBetween(2000, 2100).WithMessage("Seleccione un año entre 2000 y 2100.");
        RuleFor(x => x.Month).InclusiveBetween(1, 12).WithMessage("Seleccione un mes válido.");
        RuleFor(x => x.Quantity).GreaterThan(0).WithName("Cantidad").WithMessage(PayrollMessages.Quantity).PrecisionScale(18, 4, false)
            .WithMessage(PayrollMessages.Quantity);
        RuleFor(x => x.Amount).GreaterThan(0).WithName("Importe").WithMessage(PayrollMessages.Amount).PrecisionScale(18, 2, false).When(x => x.Amount.HasValue)
            .WithMessage(PayrollMessages.Amount);
        RuleFor(x => x.SupportReference).NotEmpty().WithName("Documento de respaldo").WithMessage(PayrollMessages.Support).MaximumLength(300)
            .WithMessage(PayrollMessages.Support);
    }
}

public sealed class GeneratePayrollRunRequestValidator : AbstractValidator<GeneratePayrollRunRequest>
{
    public GeneratePayrollRunRequestValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2000, 2100).WithMessage("Seleccione un año entre 2000 y 2100.");
        RuleFor(x => x.Month).InclusiveBetween(1, 12).WithMessage("Seleccione un mes válido.");
        RuleFor(x => x.AccountingDate).NotEmpty().WithMessage("Indique la fecha contable del rol.");
    }
}

public sealed class CreatePayrollCorrectionRequestValidator : AbstractValidator<CreatePayrollCorrectionRequest>
{
    public CreatePayrollCorrectionRequestValidator()
    {
        RuleFor(x => x.AccountingDate).NotEmpty().WithMessage("Indique la fecha contable de la corrección.");
        RuleFor(x => x.AdjustedAmounts).NotEmpty().WithMessage("Indique al menos una línea del rol con su nuevo importe.");
        RuleForEach(x => x.AdjustedAmounts).ChildRules(line =>
        {
            line.RuleFor(x => x.PayrollLineId).NotEmpty().WithName("Línea del rol").WithMessage("Seleccione la línea del rol que se corrige.");
            line.RuleFor(x => x.Amount).GreaterThan(0).WithName("Nuevo importe").WithMessage(PayrollMessages.NewAmount).PrecisionScale(18, 2, false)
                .WithMessage(PayrollMessages.NewAmount);
        });
        RuleFor(x => x.AdjustedAmounts).Must(lines => lines.Select(x => x.PayrollLineId).Distinct().Count() == lines.Count)
            .WithMessage("No repita líneas de nómina en una corrección.");
    }
}
