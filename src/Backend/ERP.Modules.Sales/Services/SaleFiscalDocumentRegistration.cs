using ERP.BuildingBlocks.Domain;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using ERP.Tributario.Sri;

namespace ERP.Modules.Sales.Services;

internal static class SaleFiscalDocumentRegistration
{
    internal static SaleFiscalDocument Create(SaleFiscalDocumentRequest request, Sale sale, Customer customer)
    {
        var documentType = request.DocumentType?.Trim();
        if (documentType != "01")
            throw new DomainException("ats_sale_document_type_unsupported", "La captura fiscal de ventas admite facturas con tipo de comprobante 01.");

        var emissionType = request.EmissionType?.Trim();
        var validEmission = emissionType switch
        {
            "F" => sale.SaleDate >= new DateOnly(2000, 1, 1),
            "E" => sale.SaleDate >= new DateOnly(2016, 1, 1),
            _ => false,
        };
        if (!validEmission)
            throw new DomainException("ats_sale_emission_type_invalid", "Indique un tipo de emisión vigente: F (física) o E (electrónica).");

        var establishment = RequireDigits(request.Establishment, 3, 3, "establecimiento");
        var emissionPoint = RequireDigits(request.EmissionPoint, 3, 3, "punto de emisión");
        var sequential = RequireDigits(request.Sequential, 1, 9, "secuencial");
        if (establishment == "000" || sequential.All(character => character == '0'))
            throw new DomainException("ats_sale_document_number_invalid", "El establecimiento y el secuencial deben ser mayores que cero.");
        var authorization = emissionType == "E"
            ? RequireDigits(request.Authorization, 49, 49, "autorización")
            : RequireDigits(request.Authorization, 3, 49, "autorización");

        decimal[] amounts = [request.NotSubjectBase, request.ZeroRateBase, request.TaxedBase, request.Vat];
        const decimal maxAmount = 999_999_999_999.99m;
        if (amounts.Any(amount => amount < 0 || amount > maxAmount || decimal.Round(amount, 2) != amount))
            throw new DomainException("ats_sale_fiscal_amount_invalid", "Ingrese bases e IVA no negativos con hasta dos decimales.");
        var postedTaxedBase = sale.Lines.Where(line => line.TaxRate > 0)
            .Sum(line => decimal.Round(line.Quantity * line.UnitPrice - line.Discount, 2));
        if (request.NotSubjectBase + request.ZeroRateBase + request.TaxedBase != sale.Subtotal
            || request.TaxedBase != postedTaxedBase || request.Vat != sale.TaxTotal)
            throw new DomainException("ats_sale_fiscal_totals_mismatch", "Las bases y el IVA del comprobante no coinciden con las líneas de la venta.");

        var paymentCodes = request.PaymentMethodCodes?.Select(code => code?.Trim() ?? string.Empty).ToArray() ?? [];
        if (paymentCodes.Length == 0 || paymentCodes.Any(code => !AtsPaymentMethods.IsValid(code, sale.SaleDate))
            || paymentCodes.Distinct(StringComparer.Ordinal).Count() != paymentCodes.Length)
            throw new DomainException("ats_sale_payment_methods_invalid", "Ingrese formas de cobro vigentes y sin códigos repetidos.");

        return new SaleFiscalDocument(documentType, emissionType!, establishment, emissionPoint, sequential, authorization,
            customer.IdentificationType, customer.IdentificationNumber, request.RelatedParty, request.NotSubjectBase,
            request.ZeroRateBase, request.TaxedBase, request.Vat, paymentCodes);
    }

    private static string RequireDigits(string? value, int min, int max, string field)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length < min || text.Length > max || !text.All(char.IsAsciiDigit))
            throw new DomainException("ats_sale_document_number_invalid", $"Revise los dígitos del campo {field}.");
        return text;
    }
}
