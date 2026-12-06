using System.Text.Json.Serialization;

namespace ERP.Modules.Sales.Dtos;

public sealed record SaleFiscalDocumentRequest(
    [property: JsonRequired] string DocumentType,
    [property: JsonRequired] string EmissionType,
    [property: JsonRequired] string Establishment,
    [property: JsonRequired] string EmissionPoint,
    [property: JsonRequired] string Sequential,
    [property: JsonRequired] string Authorization,
    [property: JsonRequired] bool RelatedParty,
    [property: JsonRequired] decimal NotSubjectBase,
    [property: JsonRequired] decimal ZeroRateBase,
    [property: JsonRequired] decimal TaxedBase,
    [property: JsonRequired] decimal Vat,
    [property: JsonRequired] IReadOnlyList<string> PaymentMethodCodes);
