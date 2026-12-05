using System.Text.Json.Serialization;

namespace ERP.Modules.Purchases.Dtos;

public sealed record PurchaseFiscalDocumentRequest(
    [property: JsonRequired] string DocumentType,
    [property: JsonRequired] string SupportCode,
    [property: JsonRequired] DateOnly IssueDate,
    [property: JsonRequired] string Establishment,
    [property: JsonRequired] string EmissionPoint,
    [property: JsonRequired] string Sequential,
    [property: JsonRequired] string Authorization,
    [property: JsonRequired] decimal NotSubjectBase,
    [property: JsonRequired] decimal ZeroRateBase,
    [property: JsonRequired] decimal TaxedBase,
    [property: JsonRequired] decimal ExemptBase,
    [property: JsonRequired] decimal Ice,
    [property: JsonRequired] decimal Vat,
    [property: JsonRequired] decimal DocumentTotal,
    IReadOnlyList<string>? PaymentMethodCodes = null,
    PurchaseIncomeWithholdingRequest? IncomeWithholding = null);

public sealed record PurchaseIncomeWithholdingRequest(
    [property: JsonRequired] DateOnly IssueDate,
    [property: JsonRequired] string Establishment,
    [property: JsonRequired] string EmissionPoint,
    [property: JsonRequired] string Sequential,
    [property: JsonRequired] string Authorization,
    [property: JsonRequired] IReadOnlyList<PurchaseIncomeWithholdingLineRequest> Lines);

public sealed record PurchaseIncomeWithholdingLineRequest(
    [property: JsonRequired] string Code,
    [property: JsonRequired] decimal Basis,
    [property: JsonRequired] decimal Rate,
    [property: JsonRequired] decimal Amount);
