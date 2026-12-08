namespace ERP.Modules.Sales.Models;

public sealed record SaleFiscalDocument(string DocumentType, string EmissionType, string Establishment, string EmissionPoint,
    string Sequential, string Authorization, string CustomerIdentificationType, string CustomerIdentificationNumber,
    bool RelatedParty, decimal NotSubjectBase, decimal ZeroRateBase, decimal TaxedBase, decimal Vat,
    IReadOnlyList<string> PaymentMethodCodes);
