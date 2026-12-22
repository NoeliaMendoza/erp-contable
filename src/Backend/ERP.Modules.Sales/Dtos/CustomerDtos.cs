using System.Text.Json.Serialization;

namespace ERP.Modules.Sales.Dtos;

public sealed record CustomerResponse(
    Guid Id,
    string IdentificationType,
    string IdentificationNumber,
    string Name,
    string? Email,
    string? Phone,
    string? Address,
    bool IsActive,
    string? IdentificationWarning,
    Guid? PriceListId = null,
    string? PriceListCode = null,
    string? PriceListName = null);

public sealed record SaveCustomerRequest(
    [property: JsonRequired] string IdentificationType,
    [property: JsonRequired] string IdentificationNumber,
    [property: JsonRequired] string Name,
    string? Email,
    string? Phone,
    string? Address,
    Guid? PriceListId = null);

public sealed record ChangeCustomerStatusRequest([property: JsonRequired] bool IsActive);
