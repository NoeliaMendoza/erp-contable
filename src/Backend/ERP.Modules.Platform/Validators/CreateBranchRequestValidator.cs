using ERP.Modules.Platform.Dtos;
using FluentValidation;

namespace ERP.Modules.Platform.Validators;

public sealed class CreateBranchRequestValidator : AbstractValidator<CreateBranchRequest>
{
    public CreateBranchRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().WithName("Código").MaximumLength(20).Matches("^[A-Za-z0-9-]+$")
            .WithMessage("El código solo admite letras, números y guiones.");
        RuleFor(x => x.Name).NotEmpty().WithName("Nombre").MaximumLength(200);
        RuleFor(x => x.Address).MaximumLength(300).WithName("Dirección");
        RuleFor(x => x.City).MaximumLength(100).WithName("Ciudad");
    }
}
