using System.Text.Json.Serialization;
using ERP.BuildingBlocks.Paging;

namespace ERP.Modules.Purchases.Dtos;

public sealed record RegisterPurchasePaymentRequest(
    [property: JsonRequired] Guid IdempotencyKey,
    [property: JsonRequired] decimal Amount,
    DateOnly? PaymentDate = null,
    string? Method = null,
    Guid? BankAccountId = null,
    string? Reference = null);

public sealed record PurchasePaymentResponse(
    Guid Id, Guid PurchaseId, DateOnly PaymentDate, decimal Amount, decimal BalanceAfter, Guid JournalEntryId,
    string Method = "Cash", Guid? BankAccountId = null, string? Reference = null);

public sealed record PayableDocumentResponse(
    Guid Id, string Number, Guid SupplierId, string SupplierName, DateOnly PurchaseDate, DateOnly DueDate,
    decimal TotalCost, decimal Balance);

public sealed record SupplierBalanceResponse(Guid SupplierId, string SupplierName, decimal Balance, int PendingDocuments);

public sealed record PayablesAging(decimal Current, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90);

public sealed record SupplierStatementDocument(
    Guid Id, string Number, DateOnly PurchaseDate, DateOnly DueDate, decimal TotalCost, decimal Paid, decimal Balance);

public sealed record SupplierStatementResponse(
    Guid SupplierId, string SupplierName, DateOnly AsOf, decimal TotalCredit, decimal TotalPaid, decimal Outstanding,
    PayablesAging Aging, PagedResult<SupplierStatementDocument> Documents);
