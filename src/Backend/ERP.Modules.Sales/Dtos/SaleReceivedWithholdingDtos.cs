using System.Text.Json.Serialization;

namespace ERP.Modules.Sales.Dtos;

public sealed record RegisterReceivedWithholdingRequest(
    [property: JsonRequired] DateOnly WithholdingDate,
    [property: JsonRequired] string Authorization,
    [property: JsonRequired] decimal IncomeTax,
    [property: JsonRequired] decimal Vat);

public sealed record SaleReceivedWithholdingResponse(Guid Id, Guid SaleId, DateOnly WithholdingDate, string Authorization,
    decimal IncomeTax, decimal Vat);
