namespace ERP.Modules.Purchases.Models;

public sealed record PurchaseFiscalDocument(string DocumentType, string SupportCode, DateOnly IssueDate,
    string Establishment, string EmissionPoint, string Sequential, string Authorization,
    decimal NotSubjectBase, decimal ZeroRateBase, decimal TaxedBase, decimal ExemptBase,
    decimal Ice, decimal Vat, decimal DocumentTotal, string SupplierIdentificationType, string SupplierIdentificationNumber,
    IReadOnlyList<string>? PaymentMethodCodes = null);
