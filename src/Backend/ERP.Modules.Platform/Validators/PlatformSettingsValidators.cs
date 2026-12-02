using ERP.Modules.Platform.Dtos;
using ERP.Tributario.Identification;
using FluentValidation;

namespace ERP.Modules.Platform.Validators;

public sealed class UpdateTenantSettingsRequestValidator : AbstractValidator<UpdateTenantSettingsRequest>
{
    public UpdateTenantSettingsRequestValidator() => RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
}

public sealed class UpdateTaxpayerRequestValidator : AbstractValidator<UpdateTaxpayerRequest>
{
    public UpdateTaxpayerRequestValidator()
    {
        RuleFor(x => x.Ruc).NotEmpty().Must(ruc => EcuadorIdValidator.ValidateRuc(ruc).IsValid)
            .WithMessage("El RUC no es válido.");
        RuleFor(x => x.LegalName).NotEmpty().MaximumLength(300);
        RuleFor(x => x.TradeName).MaximumLength(300);
        RuleFor(x => x.SpecialTaxpayerResolution).MaximumLength(50);
        RuleFor(x => x.TaxRegimeCode).MaximumLength(50).Matches("^[A-Za-z0-9_-]*$")
            .WithMessage("El código de régimen solo admite letras, números, guiones y guiones bajos.");
    }
}

public sealed class UpdateEstablishmentRequestValidator : AbstractValidator<UpdateEstablishmentRequest>
{
    public UpdateEstablishmentRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Address).MaximumLength(300);
    }
}

public sealed class UpdateEmissionPointRequestValidator : AbstractValidator<UpdateEmissionPointRequest>
{
    public UpdateEmissionPointRequestValidator()
    {
        RuleFor(x => x.Description).NotEmpty().MaximumLength(200);
    }
}

public sealed class CreateEstablishmentRequestValidator : AbstractValidator<CreateEstablishmentRequest>
{
    public CreateEstablishmentRequestValidator()
    {
        RuleFor(x => x.TaxpayerId).NotEmpty();
        RuleFor(x => x.Code).NotEmpty().Matches("^[0-9]{3}$").Must(code => code != "000");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Address).MaximumLength(300);
    }
}

public sealed class CreateEmissionPointRequestValidator : AbstractValidator<CreateEmissionPointRequest>
{
    public CreateEmissionPointRequestValidator()
    {
        RuleFor(x => x.EstablishmentId).NotEmpty();
        RuleFor(x => x.Code).NotEmpty().Matches("^[0-9]{3}$").Must(code => code != "000");
        RuleFor(x => x.Description).NotEmpty().MaximumLength(200);
    }
}
