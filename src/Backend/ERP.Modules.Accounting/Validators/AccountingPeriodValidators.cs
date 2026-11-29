using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Models;
using FluentValidation;

namespace ERP.Modules.Accounting.Validators;

/// <summary>
/// Año y mes de un período mensual. El rango coincide con el del dominio
/// (<c>AccountingPeriod.ForMonth</c>): aquí se rechaza con 400 antes de tocar la base, y el dominio
/// sigue validándolo para quien llame al servicio sin pasar por el controlador.
/// </summary>
public sealed class CreateAccountingPeriodRequestValidator : AbstractValidator<CreateAccountingPeriodRequest>
{
    public const int MinYear = 2000;
    public const int MaxYear = 2100;

    public CreateAccountingPeriodRequestValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(MinYear, MaxYear)
            .WithMessage($"Indique un año entre {MinYear} y {MaxYear}.");
        RuleFor(x => x.Month).InclusiveBetween(1, 12).WithMessage("Indique un mes entre 1 y 12.");
    }
}

/// <summary>Año a generar completo.</summary>
public sealed class GenerateYearRequestValidator : AbstractValidator<GenerateYearRequest>
{
    public GenerateYearRequestValidator() =>
        RuleFor(x => x.Year)
            .InclusiveBetween(CreateAccountingPeriodRequestValidator.MinYear, CreateAccountingPeriodRequestValidator.MaxYear)
            .WithMessage($"Indique un año entre {CreateAccountingPeriodRequestValidator.MinYear} y {CreateAccountingPeriodRequestValidator.MaxYear}.");
}

/// <summary>Cierre: el motivo es opcional, pero si viene debe caber en el historial.</summary>
public sealed class ClosePeriodRequestValidator : AbstractValidator<ClosePeriodRequest>
{
    public ClosePeriodRequestValidator() =>
        RuleFor(x => x.Reason).MaximumLength(AccountingPeriod.ReasonMaxLength)
            .WithMessage($"El motivo admite hasta {AccountingPeriod.ReasonMaxLength} caracteres.");
}

/// <summary>Reapertura: el motivo es obligatorio porque deshace una decisión de cierre.</summary>
public sealed class ReopenPeriodRequestValidator : AbstractValidator<ReopenPeriodRequest>
{
    public ReopenPeriodRequestValidator() =>
        RuleFor(x => x.Reason).Cascade(CascadeMode.Stop)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Indique el motivo de la reapertura del período.")
            .Must(r => r.Trim().Length <= AccountingPeriod.ReasonMaxLength)
            .WithMessage($"El motivo admite hasta {AccountingPeriod.ReasonMaxLength} caracteres.");
}
