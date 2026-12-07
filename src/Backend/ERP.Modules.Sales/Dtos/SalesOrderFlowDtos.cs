using System.Text.Json.Serialization;
using ERP.BuildingBlocks.Paging;

namespace ERP.Modules.Sales.Dtos;

public sealed record ProformaLineRequest(
    [property: JsonRequired] Guid ProductId,
    [property: JsonRequired] decimal Quantity,
    decimal Discount = 0m);

public sealed record CreateProformaRequest(
    [property: JsonRequired] Guid CustomerId,
    [property: JsonRequired] DateOnly ValidUntil,
    [property: JsonRequired] IReadOnlyList<ProformaLineRequest> Lines);

public sealed record ConvertProformaRequest(bool IsCredit = false, DateOnly? DueDate = null);
public sealed record ReviewSalesOrderRequest(string? Reason);
public sealed record CloseSalesOrderRequest([property: JsonRequired] string Reason);
public sealed record DeliveryLineRequest([property: JsonRequired] Guid OrderLineId,
    [property: JsonRequired] decimal Quantity);
public sealed record ConfirmSalesOrderDeliveryRequest(
    [property: JsonRequired] string IdempotencyKey,
    [property: JsonRequired] Guid WarehouseId,
    [property: JsonRequired] DateOnly DeliveryDate,
    [property: JsonRequired] IReadOnlyList<DeliveryLineRequest> Lines);

public sealed record ProformaLineResponse(Guid Id, Guid ProductId, string Sku, string Name,
    decimal Quantity, decimal UnitPrice, decimal Discount, decimal TaxRate, decimal Subtotal,
    decimal TaxAmount, decimal Total);
public sealed record ProformaResponse(Guid Id, Guid CustomerId, string CustomerName, DateOnly CreatedOn,
    DateOnly ValidUntil, string Status, Guid? ConvertedOrderId, decimal Subtotal, decimal TaxTotal,
    decimal Total, IReadOnlyList<ProformaLineResponse> Lines);
public sealed record ProformaListItem(Guid Id, string CustomerName, DateOnly CreatedOn, DateOnly ValidUntil,
    string Status, decimal Total, Guid? ConvertedOrderId);

public sealed record SalesOrderLineResponse(Guid Id, Guid ProductId, string Sku, string Name,
    bool TracksInventory, decimal Quantity, decimal DeliveredQuantity, decimal CancelledQuantity,
    decimal PendingQuantity, decimal UnitPrice, decimal Discount, decimal TaxRate, decimal Total);
public sealed record SalesOrderDeliveryLineResponse(Guid OrderLineId, Guid ProductId, string Sku,
    string Name, decimal Quantity, decimal UnitPrice, decimal Discount, decimal TaxRate,
    decimal Subtotal, decimal TaxAmount, decimal Total);
public sealed record SalesOrderDeliveryResponse(Guid Id, string IdempotencyKey, Guid WarehouseId,
    DateOnly DeliveryDate, DateTimeOffset ConfirmedAtUtc, Guid? ConfirmedBy, Guid SaleId,
    Guid? StockMovementId, Guid? JournalEntryId, decimal Total,
    IReadOnlyList<SalesOrderDeliveryLineResponse> Lines);
public sealed record SalesOrderResponse(Guid Id, Guid ProformaId, Guid CustomerId, string CustomerName,
    DateOnly OrderedOn, string Status, bool IsCredit, DateOnly? DueDate, decimal Total,
    Guid? ReviewedBy, DateTimeOffset? ReviewedAtUtc, string? ReviewDecision, string? ReviewReason,
    Guid? ClosedBy, DateTimeOffset? ClosedAtUtc, string? CloseReason,
    IReadOnlyList<SalesOrderLineResponse> Lines, IReadOnlyList<SalesOrderDeliveryResponse> Deliveries);
public sealed record SalesOrderListItem(Guid Id, Guid ProformaId, string CustomerName,
    DateOnly OrderedOn, string Status, decimal Total, decimal PendingQuantity, bool IsCredit,
    DateOnly? DueDate);
