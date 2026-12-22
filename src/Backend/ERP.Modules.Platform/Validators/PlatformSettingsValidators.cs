using ERP.Modules.Platform.Dtos;
using ERP.Tributario.Identification;
using FluentValidation;

namespace ERP.Modules.Platform.Validators;

public sealed class UpdateTenantSettingsRequestValidator : AbstractValidator<UpdateTenantSettingsRequest>
{
    public UpdateTenantSettingsRequestValidator() =>
        RuleFor(x => x.Name).NotEmpty().WithName("Nombre de la empresa").MaximumLength(200);
}

public sealed class UpdateTaxpayerRequestValidator : AbstractValidator<UpdateTaxpayerRequest>
{
    public UpdateTaxpayerRequestValidator()
    {
        RuleFor(x => x.Ruc).NotEmpty().WithName("RUC").Custom((ruc, context) =>
        {
            if (string.IsNullOrWhiteSpace(ruc))
            {
                return;
            }
            var result = EcuadorIdValidator.ValidateRuc(ruc.Trim());
            if (!result.IsValid)
            {
                // El validador explica la causa: cantidad de dígitos, provincia o dígito verificador.
                context.AddFailure(result.Errors.Count > 0 ? result.Errors[^1] : "El RUC no es válido.");
            }
        });
        RuleFor(x => x.LegalName).NotEmpty().WithName("Razón social").MaximumLength(300);
        RuleFor(x => x.TradeName).MaximumLength(300).WithName("Nombre comercial");
        RuleFor(x => x.SpecialTaxpayerResolution).MaximumLength(50).WithName("Resolución de contribuyente especial");
        RuleFor(x => x.TaxRegimeCode).MaximumLength(50).WithName("Código de régimen").Matches("^[A-Za-z0-9_-]*$")
            .WithMessage("El código de régimen solo admite letras, números, guiones y guiones bajos.");
    }
}

public sealed class UpdateEstablishmentRequestValidator : AbstractValidator<UpdateEstablishmentRequest>
{
    public UpdateEstablishmentRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithName("Nombre del establecimiento").MaximumLength(200);
        RuleFor(x => x.Address).MaximumLength(300).WithName("Dirección");
    }
}

public sealed class UpdateEmissionPointRequestValidator : AbstractValidator<UpdateEmissionPointRequest>
{
    public UpdateEmissionPointRequestValidator()
    {
        RuleFor(x => x.Description).NotEmpty().WithName("Descripción del punto de emisión").MaximumLength(200);
    }
}

public sealed class CreateEstablishmentRequestValidator : AbstractValidator<CreateEstablishmentRequest>
{
    public CreateEstablishmentRequestValidator()
    {
        RuleFor(x => x.TaxpayerId).NotEmpty().WithMessage("Seleccione el contribuyente.");
        RuleFor(x => x.Code).NotEmpty().WithName("Código del establecimiento").Matches("^[0-9]{3}$").Must(code => code != "000")
            .WithMessage("El código del establecimiento debe tener 3 dígitos, por ejemplo 001, y no puede ser 000.");
        RuleFor(x => x.Name).NotEmpty().WithName("Nombre del establecimiento").MaximumLength(200);
        RuleFor(x => x.Address).MaximumLength(300).WithName("Dirección");
    }
}

public sealed class CreateEmissionPointRequestValidator : AbstractValidator<CreateEmissionPointRequest>
{
    public CreateEmissionPointRequestValidator()
    {
        RuleFor(x => x.EstablishmentId).NotEmpty().WithMessage("Seleccione el establecimiento.");
        RuleFor(x => x.Code).NotEmpty().WithName("Código del punto de emisión").Matches("^[0-9]{3}$").Must(code => code != "000")
            .WithMessage("El código del punto de emisión debe tener 3 dígitos, por ejemplo 001, y no puede ser 000.");
        RuleFor(x => x.Description).NotEmpty().WithName("Descripción del punto de emisión").MaximumLength(200);
    }
}
