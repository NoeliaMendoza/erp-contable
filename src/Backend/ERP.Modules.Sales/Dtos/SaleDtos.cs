using System.Text.Json.Serialization;
using ERP.BuildingBlocks.Paging;

namespace ERP.Modules.Sales.Dtos;

public sealed record SaleLineRequest(
    [property: JsonRequired] Guid ProductId,
    [property: JsonRequired] decimal Quantity,
    decimal Discount = 0m);

public sealed record ConfirmSaleRequest(
    [property: JsonRequired] Guid CustomerId,
    DateOnly? SaleDate,
    [property: JsonRequired] string IdempotencyKey,
    [property: JsonRequired] Guid WarehouseId,
    [property: JsonRequired] IReadOnlyList<SaleLineRequest> Lines);

public sealed record SaleLineResponse(Guid Id, Guid ProductId, string Sku, string Name, decimal Quantity,
    decimal UnitPrice, decimal Discount, decimal TaxRate, decimal TaxAmount, decimal LineTotal);

public sealed record SaleResponse(Guid Id, string Number, string CustomerName, Guid? CustomerId,
    DateOnly SaleDate, string Status, decimal Subtotal, decimal TaxTotal, decimal Total,
    string ElectronicStatus, Guid? StockMovementId, Guid? JournalEntryId,
    IReadOnlyList<SaleLineResponse> Lines);

/// <summary>Fila resumida para reportes de ventas. No expone las líneas de la venta.</summary>
public sealed record SalesReportItem(Guid Id, string Number, string CustomerName, DateOnly SaleDate,
    string Status, decimal Subtotal, decimal TaxTotal, decimal Total);

public sealed record SalesReportSummary(int Count, decimal Subtotal, decimal TaxTotal, decimal Total);

public sealed record SalesReportResponse(DateOnly From, DateOnly To, SalesReportSummary Summary,
    PagedResult<SalesReportItem> Items);
