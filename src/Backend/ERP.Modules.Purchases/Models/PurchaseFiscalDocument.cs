namespace ERP.Modules.Purchases.Models;

public sealed record PurchaseFiscalDocument(string DocumentType, string SupportCode, DateOnly IssueDate,
    string Establishment, string EmissionPoint, string Sequential, string Authorization,
    decimal NotSubjectBase, decimal ZeroRateBase, decimal TaxedBase, decimal ExemptBase,
    decimal Ice, decimal Vat, decimal DocumentTotal, string SupplierIdentificationType, string SupplierIdentificationNumber,
    IReadOnlyList<string>? PaymentMethodCodes = null, PurchaseIncomeWithholding? IncomeWithholding = null,
    PurchaseVatWithholding? VatWithholding = null, bool? RelatedParty = null, bool? ResidentPayment = null,
    bool? WithholdingsComplete = null);

public sealed record PurchaseVatWithholding(DateOnly IssueDate, string Establishment, string EmissionPoint,
    string Sequential, string Authorization, IReadOnlyList<PurchaseVatWithholdingLine> Lines);

public sealed record PurchaseVatWithholdingLine(string Code, decimal Basis, decimal Rate, decimal Amount);

public sealed record PurchaseIncomeWithholding(DateOnly IssueDate, string Establishment, string EmissionPoint,
    string Sequential, string Authorization, IReadOnlyList<PurchaseIncomeWithholdingLine> Lines);

public sealed record PurchaseIncomeWithholdingLine(string Code, decimal Basis, decimal Rate, decimal Amount);
