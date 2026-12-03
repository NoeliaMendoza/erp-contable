using System.Net.Mail;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using ERP.Tributario.Identification;
using FluentValidation;

namespace ERP.Modules.Sales.Validators;

public sealed class SaveCustomerRequestValidator : AbstractValidator<SaveCustomerRequest>
{
    public SaveCustomerRequestValidator()
    {
        RuleFor(x => x.IdentificationType)
            .Must(ParseIdentificationType)
            .WithMessage("Seleccione un código de identificación del catálogo tributario.");

        RuleFor(x => x.IdentificationNumber).Cascade(CascadeMode.Stop)
            .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Ingrese el número de identificación.")
            .Must((request, number) => ValidIdentificationNumber(request.IdentificationType, number))
            .WithMessage("El número de identificación no corresponde al formato acordado.");

        RuleFor(x => x.Name).Cascade(CascadeMode.Stop)
            .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Ingrese el nombre.")
            .Must(n => n.Trim().Length <= Customer.NameMaxLength)
            .WithMessage($"El nombre admite como máximo {Customer.NameMaxLength} caracteres.");

        RuleFor(x => x.Email).Cascade(CascadeMode.Stop)
            .Must(email => string.IsNullOrWhiteSpace(email) || IsValidEmail(email))
            .WithMessage("Ingrese un email válido.")
            .Must(email => email is null || email.Trim().Length <= Customer.EmailMaxLength)
            .WithMessage($"El email admite como máximo {Customer.EmailMaxLength} caracteres.");

        RuleFor(x => x.Phone)
            .Must(phone => phone is null || phone.Trim().Length <= Customer.PhoneMaxLength)
            .WithMessage($"El teléfono admite como máximo {Customer.PhoneMaxLength} caracteres.");

        RuleFor(x => x.Address)
            .Must(address => address is null || address.Trim().Length <= Customer.AddressMaxLength)
            .WithMessage($"La dirección admite como máximo {Customer.AddressMaxLength} caracteres.");
    }

    public static bool ParseIdentificationType(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && EcuadorIdentificationCatalog.TryGetType(value, out _);

    public static bool ValidIdentificationNumber(string? typeValue, string? number)
    {
        var result = EcuadorIdentificationCatalog.Validate(typeValue, number, EcuadorIdentificationSubject.Customer);
        return result.IsValid && result.NormalizedNumber.Length <= Customer.IdentificationNumberMaxLength;
    }

    private static bool IsValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return true;
        }

        try
        {
            _ = new MailAddress(email.Trim());
            return true;
        }
        catch
        {
            return false;
        }
    }
}
