using ERP.Modules.Accounting.Dtos;
using FluentValidation;

namespace ERP.Modules.Accounting.Validators;

/// <summary>
/// Validación de forma del asiento manual en la frontera HTTP. Rechaza elementos nulos en
/// <c>Lines</c> antes de acceder a sus propiedades. Las reglas contables de negocio
/// (mínimo dos líneas, partida doble, cuentas activas/movibles y período abierto) las valida
/// <see cref="Services.AccountingPostingService"/> con códigos 422/409 estables.
/// </summary>
public sealed class CreateManualJournalEntryRequestValidator : AbstractValidator<CreateManualJournalEntryRequest>
{
    public CreateManualJournalEntryRequestValidator()
    {
        RuleFor(x => x.OperationId)
            .NotEqual(Guid.Empty)
            .WithMessage("Indique el identificador estable de la operación manual.");

        RuleFor(x => x.AccountingDate)
            .NotEqual(default(DateOnly))
            .WithMessage("Indique la fecha contable del asiento.");

        RuleFor(x => x.Lines)
            .Cascade(CascadeMode.Stop)
            .NotNull()
            .WithMessage("Incluya las líneas del asiento manual.")
            .Must(lines => lines.All(l => l is not null))
            .WithMessage("Todas las líneas del asiento manual deben ser válidas.");

        RuleForEach(x => x.Lines)
            .Where(l => l is not null)
            .ChildRules(line =>
            {
                line.RuleFor(l => l.AccountCode)
                    .Must(c => !string.IsNullOrWhiteSpace(c))
                    .WithMessage("Seleccione una cuenta contable válida en cada línea.");
            })
            .When(x => x.Lines is not null);
    }
}
