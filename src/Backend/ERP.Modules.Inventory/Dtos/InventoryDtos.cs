using System.Text.Json.Serialization;
using ERP.BuildingBlocks.Paging;

namespace ERP.Modules.Inventory.Dtos;

// Contrato v1 del catálogo de Inventario. TenantId nunca viaja en las solicitudes: lo fija el servidor.

public sealed record UnitResponse(Guid Id, string Code, string Name, bool IsActive);

public sealed record SaveUnitRequest(string Code, string Name);

public sealed record CategoryResponse(Guid Id, string Name, bool IsActive);

public sealed record SaveCategoryRequest(string Name);

/// <param name="Kind">"Product", "Service" o "Kit".</param>
/// <param name="VatTreatment">"Standard" (gravado tarifa general), "ZeroRated" (0 %), "Exempt" (exento) o "NotSubject" (no objeto).</param>
public sealed record ProductResponse(
    Guid Id,
    string Sku,
    string Name,
    string Kind,
    Guid UnitId,
    string UnitCode,
    string UnitName,
    decimal Price,
    bool IsActive,
    string VatTreatment,
    Guid? CategoryId,
    string? CategoryName,
    string? Barcode,
    string? Description,
    decimal? Cost,
    bool TracksInventory,
    decimal? MinStock,
    string TrackingMode = "None",
    Guid? VariantGroupId = null,
    IReadOnlyList<ProductVariantAttributeDto>? VariantAttributes = null,
    IReadOnlyList<KitComponentResponse>? KitComponents = null);

/// <param name="Kind">"Product" (producto), "Service" (servicio) o "Kit" (kit comercial).</param>
/// <param name="Price">Precio de venta en USD, máximo 4 decimales, no negativo.</param>
/// <param name="VatTreatment">Obligatorio: "Standard", "ZeroRated", "Exempt" o "NotSubject".</param>
/// <param name="CategoryId">Opcional.</param>
/// <param name="Barcode">Opcional; único por empresa.</param>
/// <param name="Cost">Costo referencial opcional, USD, máximo 4 decimales.</param>
/// <param name="TracksInventory">Opcional: por defecto true para productos y false para servicios y kits.</param>
/// <param name="MinStock">Opcional; solo si controla inventario.</param>
public sealed record SaveProductRequest(
    string Sku,
    string Name,
    string Kind,
    [property: JsonRequired] Guid UnitId,
    [property: JsonRequired] decimal Price,
    string? VatTreatment,
    Guid? CategoryId = null,
    string? Barcode = null,
    string? Description = null,
    decimal? Cost = null,
    bool? TracksInventory = null,
    decimal? MinStock = null,
    string? TrackingMode = null,
    IReadOnlyList<SaveKitComponentRequest>? KitComponents = null);

/// <summary>Activar o desactivar (baja lógica). No existe borrado físico. Obligatorio: sin él no se asume false.</summary>
public sealed record ChangeStatusRequest([property: JsonRequired] bool IsActive);

// ── Bodegas, existencias y kardex (INV-03) ─────────────────────────────────────────────────────

public sealed record WarehouseResponse(Guid Id, string Code, string Name, bool IsDefault, bool IsActive);

/// <param name="Code">Único por empresa; letras, números, guion o guion bajo. Se guarda en mayúsculas.</param>
public sealed record CreateWarehouseRequest(string Code, string Name);

public sealed record RenameWarehouseRequest(string Name);

/// <summary>Existencia de un artículo que controla inventario en una bodega. Valor = existencia × costo promedio.</summary>
public sealed record StockItemResponse(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    bool IsActive,
    decimal QuantityOnHand,
    decimal QuantityReserved,
    decimal Available,
    decimal AverageCost,
    decimal TotalValue,
    decimal? MinStock,
    bool BelowMinimum,
    string? Barcode = null,
    string TrackingMode = "None");

/// <summary>Existencias de una bodega con el valor total del inventario mostrado.</summary>
public sealed record StockReportResponse(WarehouseResponse Warehouse, PagedResult<StockItemResponse> Items, decimal TotalValue);

public sealed record KardexLotEntryResponse(string LotCode, DateOnly ExpirationDate, decimal Quantity, decimal ReceiptUnitCost);

public sealed record KardexSerialEntryResponse(string SerialNumber, decimal ReceiptUnitCost);

/// <summary>Fila del kardex: una línea de movimiento con el saldo que dejó.</summary>
/// <param name="Kind">"Entrada" o "Salida".</param>
/// <param name="QuantityAfter">Null en movimientos registrados antes de INV-03.</param>
public sealed record KardexEntryResponse(
    Guid MovementId,
    long Sequence,
    DateOnly MovementDate,
    DateTimeOffset RegisteredAtUtc,
    string Kind,
    string SourceModule,
    string SourceDocumentType,
    Guid SourceDocumentId,
    decimal QuantityIn,
    decimal QuantityOut,
    decimal? UnitCost,
    decimal LineCost,
    decimal? QuantityAfter,
    decimal? AverageCostAfter,
    IReadOnlyList<KardexLotEntryResponse>? Lots = null,
    IReadOnlyList<KardexSerialEntryResponse>? Serials = null);

/// <summary>Kardex de un artículo en una bodega, del movimiento más antiguo al más reciente.</summary>
public sealed record KardexResponse(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    WarehouseResponse Warehouse,
    decimal QuantityOnHand,
    decimal AverageCost,
    PagedResult<KardexEntryResponse> Entries);

// ── Trazabilidad por lotes y series (INV-06) ───────────────────────────────────────────────────

public sealed record StockLotResponse(
    Guid Id,
    Guid WarehouseId,
    Guid ProductId,
    string LotCode,
    DateOnly ExpirationDate,
    decimal QuantityOnHand,
    bool IsExpired,
    decimal ReceiptUnitCost,
    decimal WarehouseAverageCost,
    decimal TotalValue);

public sealed record ProductLotsResponse(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    string TrackingMode,
    WarehouseResponse Warehouse,
    DateOnly AsOfDate,
    decimal WarehouseAverageCost,
    IReadOnlyList<StockLotResponse> Lots);

public sealed record FefoLotProposalItemResponse(
    Guid LotId,
    string LotCode,
    DateOnly ExpirationDate,
    decimal AvailableQuantity,
    decimal AllocatedQuantity,
    decimal ReceiptUnitCost,
    decimal WarehouseAverageCost);

public sealed record FefoProposalResponse(
    Guid ProductId,
    Guid WarehouseId,
    DateOnly Date,
    decimal RequestedQuantity,
    decimal AllocatedQuantity,
    decimal WarehouseAverageCost,
    IReadOnlyList<FefoLotProposalItemResponse> Allocations);

public sealed record ProductSerialResponse(
    Guid Id,
    Guid ProductId,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    string SerialNumber,
    string Status,
    decimal ReceiptUnitCost,
    decimal WarehouseAverageCost);

public sealed record ProductSerialsResponse(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    string TrackingMode,
    WarehouseResponse? Warehouse,
    IReadOnlyList<ProductSerialResponse> Serials);
