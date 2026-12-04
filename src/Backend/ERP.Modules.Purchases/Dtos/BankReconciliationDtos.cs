using System.Text.Json.Serialization;

namespace ERP.Modules.Purchases.Dtos;

public sealed record BankMovementResponse(
    Guid Id, DateOnly Date, string Reference, decimal Amount, string Description,
    Guid? PurchasePaymentId, DateTimeOffset? ReconciledAtUtc);

public sealed record PendingBankPaymentResponse(
    Guid Id, Guid PurchaseId, string PurchaseNumber, string SupplierName,
    DateOnly PaymentDate, decimal Amount, string? Reference);

public sealed record ReconcileBankMovementRequest([property: JsonRequired] Guid PaymentId);
