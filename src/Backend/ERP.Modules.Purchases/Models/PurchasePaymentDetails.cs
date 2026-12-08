using ERP.BuildingBlocks.Domain;

namespace ERP.Modules.Purchases.Models;

internal enum PurchasePaymentMethod
{
    Cash,
    BankTransfer,
}

internal sealed record PurchasePaymentDetails
{
    public const int ReferenceMaxLength = 100;

    private PurchasePaymentDetails(PurchasePaymentMethod method, string? reference, Guid? bankAccountId)
    {
        Method = method;
        Reference = reference;
        BankAccountId = bankAccountId;
    }

    public PurchasePaymentMethod Method { get; }
    public string? Reference { get; }
    public Guid? BankAccountId { get; }

    public static PurchasePaymentDetails Parse(string? method, string? reference, Guid? bankAccountId = null)
    {
        var paymentMethod = method?.Trim().ToUpperInvariant() switch
        {
            null or "CASH" => PurchasePaymentMethod.Cash,
            "BANKTRANSFER" => PurchasePaymentMethod.BankTransfer,
            _ => throw new DomainException("purchase_payment_method_invalid", "Seleccione efectivo o transferencia bancaria."),
        };

        var normalizedReference = reference?.Trim();
        if (normalizedReference is { Length: > ReferenceMaxLength } || normalizedReference?.Any(char.IsControl) == true)
            throw new DomainException("purchase_payment_reference_invalid", "La referencia admite hasta 100 caracteres y no puede contener caracteres de control.");

        if (string.IsNullOrEmpty(normalizedReference))
        {
            if (paymentMethod == PurchasePaymentMethod.BankTransfer)
                throw new DomainException("purchase_payment_reference_required", "Indique la referencia de la transferencia bancaria.");
            normalizedReference = null;
        }

        if (paymentMethod == PurchasePaymentMethod.BankTransfer && (bankAccountId is null || bankAccountId == Guid.Empty))
            throw new DomainException("purchase_payment_bank_required", "Seleccione la cuenta bancaria de origen.");
        if (paymentMethod == PurchasePaymentMethod.Cash && bankAccountId is not null)
            throw new DomainException("purchase_payment_bank_not_allowed", "El pago en efectivo usa la cuenta de Caja.");

        return new PurchasePaymentDetails(paymentMethod, normalizedReference, bankAccountId);
    }
}
