using System.Text.Json.Serialization;
using ERP.Modules.Purchases.Models;

namespace ERP.Modules.Purchases.Dtos;

public sealed record RegisterPurchaseLineRequest(
    [property: JsonRequired] Guid ProductId,
    [property: JsonRequired] decimal Quantity,
    [property: JsonRequired] decimal UnitCost);

public sealed record RegisterPurchaseRequest(
    [property: JsonRequired] Guid SupplierId,
    DateOnly? PurchaseDate,
    [property: JsonRequired] IReadOnlyList<RegisterPurchaseLineRequest> Lines,
    DateOnly? DueDate = null, PurchaseFiscalDocumentRequest? FiscalDocument = null);

public sealed record PurchaseLineResponse(
    Guid Id,
    Guid ProductId,
    string Code,
    string Name,
    string UnitCode,
    decimal Quantity,
    decimal UnitCost,
    decimal LineCost);

public sealed record PurchaseResponse(
    Guid Id,
    string Number,
    Guid SupplierId,
    string SupplierName,
    DateOnly PurchaseDate,
    Guid WarehouseId,
    string Status,
    decimal TotalCost,
    Guid? StockMovementId,
    Guid? JournalEntryId,
    IReadOnlyList<PurchaseLineResponse> Lines,
    DateOnly? DueDate = null, PurchaseFiscalDocument? FiscalDocument = null);

public sealed record CancelPurchaseRequest(
    [property: JsonRequired] Guid CorrectionId,
    [property: JsonRequired] DateOnly Date,
    string? Reason,
    string? SupplierCreditNoteReference,
    [property: JsonRequired] bool RefundConfirmed);

public sealed record PurchaseReturnLineRequest(
    [property: JsonRequired] Guid PurchaseLineId,
    [property: JsonRequired] decimal Quantity);

public sealed record ReturnPurchaseRequest(
    [property: JsonRequired] Guid CorrectionId,
    [property: JsonRequired] DateOnly Date,
    string? Reason,
    string? SupplierCreditNoteReference,
    [property: JsonRequired] bool RefundConfirmed,
    [property: JsonRequired] IReadOnlyList<PurchaseReturnLineRequest> Lines);

public sealed record PurchaseCancellationResponse(Guid PurchaseId, Guid CorrectionId, Guid StockMovementId,
    Guid JournalEntryId, decimal TotalCost, bool AlreadyProcessed);
