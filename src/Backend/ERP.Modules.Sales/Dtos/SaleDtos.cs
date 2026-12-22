using System.Text.Json.Serialization;
using ERP.BuildingBlocks.Paging;
using ERP.Modules.Sales.Models;

namespace ERP.Modules.Sales.Dtos;

public sealed record SaleLineRequest(
    [property: JsonRequired] Guid ProductId,
    [property: JsonRequired] decimal Quantity,
    decimal Discount = 0m,
    IReadOnlyList<SaleLotRequest>? Lots = null,
    IReadOnlyList<string>? SerialNumbers = null,
    decimal? UnitPrice = null);

public sealed record SaleLotRequest(
    [property: JsonRequired] string LotCode,
    [property: JsonRequired] decimal Quantity);

public sealed record ConfirmSaleRequest(
    [property: JsonRequired] Guid CustomerId,
    DateOnly? SaleDate,
    [property: JsonRequired] string IdempotencyKey,
    [property: JsonRequired] Guid WarehouseId,
    [property: JsonRequired] IReadOnlyList<SaleLineRequest> Lines,
    Guid? EstablishmentId = null,
    Guid? EmissionPointId = null,
    bool SimulateElectronicInvoice = false,
    bool IsCredit = false,
    DateOnly? DueDate = null, SaleFiscalDocumentRequest? FiscalDocument = null);

public sealed record SaleLineComponentResponse(
    Guid ComponentProductId,
    string Sku,
    string Name,
    decimal QuantityPerKit,
    decimal TotalQuantity);

public sealed record SaleLineResponse(
    Guid Id,
    Guid ProductId,
    string Sku,
    string Name,
    decimal Quantity,
    decimal UnitPrice,
    decimal Discount,
    decimal TaxRate,
    decimal TaxAmount,
    decimal LineTotal,
    Guid? PriceListId = null,
    string? PriceListCode = null,
    decimal? SuggestedUnitPrice = null,
    bool PriceOverridden = false,
    IReadOnlyList<SaleLineComponentResponse>? KitComponents = null);

public sealed record SuggestedSalePriceResponse(
    Guid CustomerId,
    Guid ProductId,
    decimal Quantity,
    DateOnly Date,
    decimal SuggestedUnitPrice,
    decimal BaseProductPrice,
    Guid? PriceListId,
    string? PriceListCode,
    string? PriceListName,
    decimal? AppliedMinQuantity,
    bool CanOverridePrice);

public sealed record SaleResponse(Guid Id, string Number, string CustomerName, Guid? CustomerId,
    DateOnly SaleDate, string Status, decimal Subtotal, decimal TaxTotal, decimal Total,
    string ElectronicStatus, Guid? StockMovementId, Guid? JournalEntryId,
    long? InvoiceSequential, string? AccessKey, string? EstablishmentCode, string? EmissionPointCode,
    IReadOnlyList<SaleLineResponse> Lines, bool IsCredit = false, DateOnly? DueDate = null, SaleFiscalDocument? FiscalDocument = null);

public sealed record SimulatedInvoiceSummary(
    Guid SaleId,
    string SaleNumber,
    string CustomerName,
    DateOnly IssueDate,
    decimal Total,
    string ElectronicStatus,
    long InvoiceSequential,
    string AccessKey,
    string EstablishmentCode,
    string EmissionPointCode,
    string SchemaVersion);

public sealed record SimulatedInvoiceDetail(
    Guid SaleId,
    string SaleNumber,
    string CustomerName,
    DateOnly IssueDate,
    decimal Total,
    string ElectronicStatus,
    long InvoiceSequential,
    string AccessKey,
    string EstablishmentCode,
    string EmissionPointCode,
    string SchemaVersion,
    string Xml);

public sealed record ReceivableItem(Guid SaleId, string Number, DateOnly SaleDate, DateOnly DueDate,
    decimal Amount, int DaysOverdue, string Status);

public sealed record ReceivablesAging(decimal Current, decimal Days1To30, decimal Days31To60,
    decimal Days61To90, decimal Over90);

public sealed record CustomerStatement(Guid CustomerId, string CustomerName, decimal TotalCredit,
    decimal Outstanding, ReceivablesAging Aging, IReadOnlyList<ReceivableItem> Items);

public sealed record CancelSaleRequest(
    [property: JsonRequired] Guid CorrectionId,
    [property: JsonRequired] DateOnly Date,
    string? Reason,
    [property: JsonRequired] bool RefundConfirmed);

public sealed record ReturnSaleLineRequest(
    [property: JsonRequired] Guid SaleLineId,
    [property: JsonRequired] decimal Quantity,
    IReadOnlyList<SaleLotRequest>? Lots = null,
    IReadOnlyList<string>? SerialNumbers = null);

public sealed record ReturnSaleRequest(
    [property: JsonRequired] Guid CorrectionId,
    [property: JsonRequired] DateOnly Date,
    string? Reason,
    [property: JsonRequired] bool RefundConfirmed,
    [property: JsonRequired] IReadOnlyList<ReturnSaleLineRequest> Lines);

public sealed record SaleReturnLineResponse(Guid SaleLineId, decimal Quantity, decimal Subtotal, decimal Tax, decimal Discount);

public sealed record SaleReturnResponse(Guid SaleId, Guid CorrectionId, Guid? StockMovementId, Guid? JournalEntryId,
    decimal StockCost, SimulatedSaleCreditNote CreditNote, IReadOnlyList<SaleReturnLineResponse> Lines, bool AlreadyProcessed);

public sealed record SimulatedSaleCreditNote(string Reference, string Status, Guid OriginalSaleId,
    DateOnly Date, decimal Subtotal, decimal TaxTotal, decimal Total);

public sealed record SaleCancellationResponse(Guid SaleId, Guid CorrectionId, Guid? StockMovementId,
    Guid JournalEntryId, decimal StockCost, SimulatedSaleCreditNote CreditNote, bool AlreadyProcessed);

/// <summary>Fila resumida para reportes de ventas. No expone las líneas de la venta.</summary>
public sealed record SalesReportItem(Guid Id, string Number, string CustomerName, DateOnly SaleDate,
    string Status, decimal Subtotal, decimal TaxTotal, decimal Total);

public sealed record SalesReportSummary(int Count, decimal Subtotal, decimal TaxTotal, decimal Total);

public sealed record SalesReportResponse(DateOnly From, DateOnly To, SalesReportSummary Summary,
    PagedResult<SalesReportItem> Items);
