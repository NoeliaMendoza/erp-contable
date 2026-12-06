using System.Text.Json.Serialization;

namespace ERP.Modules.Purchases.Dtos;

public sealed record CreatePurchaseBankAccountRequest(string Name, string LastFour, string LedgerAccountCode);

public sealed record SetPurchaseBankAccountStatusRequest([property: JsonRequired] bool IsActive);

public sealed record PurchaseBankAccountResponse(Guid Id, string Name, string LastFour, bool IsActive);
