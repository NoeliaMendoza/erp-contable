using System.Text.Json.Serialization;

namespace ERP.Modules.Sales.Dtos;

public sealed record RegisterSaleCollectionRequest(
    [property: JsonRequired] Guid IdempotencyKey,
    [property: JsonRequired] DateOnly Date,
    [property: JsonRequired] decimal Amount,
    [property: JsonRequired] Guid BankAccountId,
    [property: JsonRequired] string Reference);

public sealed record SaleCollectionResponse(Guid Id, Guid SaleId, DateOnly Date, decimal Amount, decimal BalanceAfter,
    Guid BankAccountId, string Reference, Guid JournalEntryId);
