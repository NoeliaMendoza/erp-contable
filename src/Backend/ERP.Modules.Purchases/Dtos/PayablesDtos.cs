using System.Text.Json.Serialization;

namespace ERP.Modules.Purchases.Dtos;

public sealed record RegisterPurchasePaymentRequest(
    [property: JsonRequired] Guid IdempotencyKey,
    [property: JsonRequired] decimal Amount,
    DateOnly? PaymentDate = null);

public sealed record PurchasePaymentResponse(
    Guid Id, Guid PurchaseId, DateOnly PaymentDate, decimal Amount, decimal BalanceAfter, Guid JournalEntryId);

public sealed record PayableDocumentResponse(
    Guid Id, string Number, Guid SupplierId, string SupplierName, DateOnly PurchaseDate, DateOnly DueDate,
    decimal TotalCost, decimal Balance);

public sealed record SupplierBalanceResponse(Guid SupplierId, string SupplierName, decimal Balance, int PendingDocuments);
