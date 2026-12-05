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
        var withholding = request.IncomeWithholding is { } air ? CreateWithholding(air, registrationDate) : null;

        return new PurchaseFiscalDocument(documentType, supportCode, issueDate, establishment, emissionPoint, sequential, authorization,
            request.NotSubjectBase, request.ZeroRateBase, request.TaxedBase, request.ExemptBase, request.Ice, request.Vat, request.DocumentTotal,
            supplier.IdentificationType, supplier.IdentificationNumber, paymentCodes, withholding);
    }

    private static PurchaseIncomeWithholding CreateWithholding(PurchaseIncomeWithholdingRequest request, DateOnly registrationDate)
    {
        if (request.IssueDate < registrationDate)
            throw new DomainException("purchase_withholding_date_invalid", "La emisión de la retención no puede ser anterior al registro de la compra.");
        if (request.Lines is not { Count: > 0 } || request.Lines.Any(line => line is null))
            throw new DomainException("purchase_withholding_lines_required", "Ingrese al menos un concepto de retención de renta.");

        var establishment = RequireDigits(request.Establishment, 3, 3, "establecimiento de retención");
        var emissionPoint = RequireDigits(request.EmissionPoint, 3, 3, "punto de emisión de retención");
        var sequential = RequireDigits(request.Sequential, 1, 9, "secuencial de retención");
        if (sequential.All(character => character == '0'))
            throw new DomainException("purchase_fiscal_number_invalid", "El secuencial de retención debe ser mayor que cero.");
        var authorization = RequireDigits(request.Authorization, 10, 49, "autorización de retención");

        var lines = new List<PurchaseIncomeWithholdingLine>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            var code = line.Code?.Trim() ?? string.Empty;
            if (AtsIncomeWithholdingCatalog.Validate(code, request.IssueDate, line.Basis, line.Rate, line.Amount) is { } issue)
                throw new DomainException(issue.Code, issue.Message);
            lines.Add(new PurchaseIncomeWithholdingLine(code, line.Basis, line.Rate, line.Amount));
        }
        return new PurchaseIncomeWithholding(request.IssueDate, establishment, emissionPoint, sequential, authorization, lines);
    }

    private static string RequireDigits(string? value, int min, int max, string field)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length < min || text.Length > max || !text.All(char.IsAsciiDigit))
            throw new DomainException("purchase_fiscal_number_invalid", $"Revise los dígitos del campo {field}.");
        return text;
    }
}
