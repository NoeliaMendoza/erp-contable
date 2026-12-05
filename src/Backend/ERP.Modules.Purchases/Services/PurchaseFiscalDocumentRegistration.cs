using ERP.BuildingBlocks.Domain;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Models;
using ERP.Tributario.Sri;

namespace ERP.Modules.Purchases.Services;

internal static class PurchaseFiscalDocumentRegistration
{
    internal static PurchaseFiscalDocument Create(PurchaseFiscalDocumentRequest request, Supplier supplier, DateOnly registrationDate)
    {
        var documentType = request.DocumentType?.Trim() ?? string.Empty;
        var supportCode = request.SupportCode?.Trim() ?? string.Empty;
        var issueDate = request.IssueDate;
        if (issueDate == default || issueDate > registrationDate)
            throw new DomainException("purchase_fiscal_date_invalid", "La fecha de emisión debe ser igual o anterior a la fecha de registro.");
        var catalogIssues = AtsPurchaseDocumentCatalog.Validate(documentType, supportCode, issueDate);
        if (catalogIssues.Count != 0)
            throw new DomainException(catalogIssues[0].Code, catalogIssues[0].Message);

        var establishment = RequireDigits(request.Establishment, 3, 3, "establecimiento");
        var emissionPoint = RequireDigits(request.EmissionPoint, 3, 3, "punto de emisión");
        var sequential = RequireDigits(request.Sequential, 1, 9, "secuencial");
        if (sequential.All(character => character == '0'))
            throw new DomainException("purchase_fiscal_number_invalid", "El secuencial debe ser mayor que cero.");
        var authorization = RequireDigits(request.Authorization, 3, 49, "autorización");

        decimal[] amounts = [request.NotSubjectBase, request.ZeroRateBase, request.TaxedBase, request.ExemptBase, request.Ice, request.Vat];
        const decimal maxFiscalAmount = 999_999_999_999.99m;
        if (amounts.Append(request.DocumentTotal).Any(amount => amount < 0 || amount > maxFiscalAmount || decimal.Round(amount, 2) != amount))
            throw new DomainException("purchase_fiscal_amount_invalid", "Los importes fiscales deben ser no negativos y admitir hasta dos decimales.");
        if (amounts.Sum() != request.DocumentTotal)
            throw new DomainException("purchase_fiscal_total_mismatch", "Las bases más el IVA y el ICE no coinciden con el total del comprobante.");
        var paymentCodes = request.PaymentMethodCodes?.Select(code => code?.Trim() ?? string.Empty).ToArray() ?? [];
        if (AtsPaymentMethods.ValidatePurchase(paymentCodes, issueDate, request.DocumentTotal) is { } paymentIssue)
            throw new DomainException(paymentIssue.Code, paymentIssue.Message);

        return new PurchaseFiscalDocument(documentType, supportCode, issueDate, establishment, emissionPoint, sequential, authorization,
            request.NotSubjectBase, request.ZeroRateBase, request.TaxedBase, request.ExemptBase, request.Ice, request.Vat, request.DocumentTotal,
            supplier.IdentificationType, supplier.IdentificationNumber, paymentCodes);
    }

    private static string RequireDigits(string? value, int min, int max, string field)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length < min || text.Length > max || !text.All(char.IsAsciiDigit))
            throw new DomainException("purchase_fiscal_number_invalid", $"Revise los dígitos del campo {field}.");
        return text;
    }
}
