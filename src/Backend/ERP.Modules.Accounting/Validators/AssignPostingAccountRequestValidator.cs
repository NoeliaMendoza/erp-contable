using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Models;
using FluentValidation;

namespace ERP.Modules.Accounting.Validators;

/// <summary>
/// La cuenta se identifica por su código del plan. Un formato imposible se rechaza aquí (400) en
/// lugar de consultar la base: el código válido se normaliza después con <c>Account.NormalizeCode</c>.
/// </summary>
public sealed class AssignPostingAccountRequestValidator : AbstractValidator<AssignPostingAccountRequest>
{
    public AssignPostingAccountRequestValidator() =>
        RuleFor(x => x.AccountCode).Cascade(CascadeMode.Stop)
            .Must(c => !string.IsNullOrWhiteSpace(c)).WithMessage("Seleccione la cuenta.")
            .Must(c => c.Trim().Length <= Account.CodeMaxLength)
            .WithMessage($"El código admite como máximo {Account.CodeMaxLength} caracteres.")
            .Must(c => c.Trim().All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'))
            .WithMessage("El código solo admite letras, números, punto, guion y guion bajo.");
}
