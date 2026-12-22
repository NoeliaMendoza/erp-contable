using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Models;
using ERP.Tributario.Identification;
using FluentValidation;

namespace ERP.Modules.Platform.Validators;

public sealed class SavePayrollEmployeeRequestValidator : AbstractValidator<SavePayrollEmployeeRequest>
{
    public SavePayrollEmployeeRequestValidator()
    {
        RuleFor(x => x.Identification)
            .Must(identification => EcuadorIdValidator.ValidateCedula(identification).IsValid)
            .WithMessage("La identificación del empleado debe ser una cédula ecuatoriana válida.");
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Position).NotEmpty().MaximumLength(120);
        RuleFor(x => x.HireDate).NotEmpty();
        RuleFor(x => x.TerminationDate).Must((request, end) => !end.HasValue || end.Value >= request.HireDate)
            .WithMessage("La fecha de salida no puede ser anterior al ingreso.");
        RuleFor(x => x.MonthlySalary).GreaterThan(0).PrecisionScale(18, 2, false);
    }
}

public sealed class SavePayrollConceptRequestValidator : AbstractValidator<SavePayrollConceptRequest>
{
    public SavePayrollConceptRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(40).Matches("^[A-Za-z0-9_-]+$");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Kind).IsInEnum();
        RuleFor(x => x.DebitAccountCode).NotEmpty().MaximumLength(30);
        RuleFor(x => x.CreditAccountCode).NotEmpty().MaximumLength(30)
            .NotEqual(x => x.DebitAccountCode).WithMessage("Las cuentas del debe y haber deben ser distintas.");
    }
}

public sealed class SavePayrollParameterVersionRequestValidator : AbstractValidator<SavePayrollParameterVersionRequest>
{
    public SavePayrollParameterVersionRequestValidator()
    {
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Value).GreaterThanOrEqualTo(0).PrecisionScale(18, 4, false);
        RuleFor(x => x.Value).LessThanOrEqualTo(1)
            .When(x => x.Mode is PayrollCalculationMode.SalaryPercentage or PayrollCalculationMode.GrossIncomePercentage);
        RuleFor(x => x.CapAmount).GreaterThan(0).PrecisionScale(18, 2, false).When(x => x.CapAmount.HasValue);
        RuleFor(x => x.EffectiveFrom).NotEmpty();
        RuleFor(x => x.EffectiveTo).Must((request, end) => !end.HasValue || end.Value >= request.EffectiveFrom)
            .WithMessage("La vigencia final no puede ser anterior a la inicial.");
        RuleFor(x => x.Source).NotEmpty().MaximumLength(500);
        RuleFor(x => x.SourceDate).NotEmpty();
    }
}

public sealed class CreatePayrollNoveltyRequestValidator : AbstractValidator<CreatePayrollNoveltyRequest>
{
    public CreatePayrollNoveltyRequestValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty();
        RuleFor(x => x.ConceptId).NotEmpty();
        RuleFor(x => x.Year).InclusiveBetween(2000, 2100);
        RuleFor(x => x.Month).InclusiveBetween(1, 12);
        RuleFor(x => x.Quantity).GreaterThan(0).PrecisionScale(18, 4, false);
        RuleFor(x => x.Amount).GreaterThan(0).PrecisionScale(18, 2, false).When(x => x.Amount.HasValue);
        RuleFor(x => x.SupportReference).NotEmpty().MaximumLength(300);
    }
}

public sealed class GeneratePayrollRunRequestValidator : AbstractValidator<GeneratePayrollRunRequest>
{
    public GeneratePayrollRunRequestValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2000, 2100);
        RuleFor(x => x.Month).InclusiveBetween(1, 12);
        RuleFor(x => x.AccountingDate).NotEmpty();
    }
}

public sealed class CreatePayrollCorrectionRequestValidator : AbstractValidator<CreatePayrollCorrectionRequest>
{
    public CreatePayrollCorrectionRequestValidator()
    {
        RuleFor(x => x.AccountingDate).NotEmpty();
        RuleFor(x => x.AdjustedAmounts).NotEmpty();
        RuleForEach(x => x.AdjustedAmounts).ChildRules(line =>
        {
            line.RuleFor(x => x.PayrollLineId).NotEmpty();
            line.RuleFor(x => x.Amount).GreaterThan(0).PrecisionScale(18, 2, false);
        });
        RuleFor(x => x.AdjustedAmounts).Must(lines => lines.Select(x => x.PayrollLineId).Distinct().Count() == lines.Count)
            .WithMessage("No repita líneas de nómina en una corrección.");
    }
}
