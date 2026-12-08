namespace ERP.Modules.Inventory.Contracts;

/// <summary>
/// Tratamiento de IVA del artículo. NO guarda porcentajes: Ventas/Compras resuelven el código SRI y el
/// porcentaje vigente en la fecha del documento con <c>TaxRateCatalog</c> (ninguna tarifa es constante).
/// </summary>
public enum VatTreatment
{
    /// <summary>Gravado con la tarifa general vigente.</summary>
    Standard = 1,

    /// <summary>Gravado con tarifa 0 %.</summary>
    ZeroRated = 2,

    /// <summary>Exento de IVA.</summary>
    Exempt = 3,

    /// <summary>No objeto de IVA.</summary>
    NotSubject = 4,
}

/// <summary>Modo de trazabilidad individual de inventario por artículo (INV-06).</summary>
public enum InventoryTrackingMode
{
    /// <summary>Sin trazabilidad por lote ni serie (por defecto y compatible con artículos previos).</summary>
    None = 0,

    /// <summary>Control por lote con fecha de caducidad, despacho FEFO y bloqueo de lotes vencidos.</summary>
    Lot = 1,

    /// <summary>Control por número de serie único por empresa y artículo.</summary>
    Serial = 2,
}

/// <summary>Componente de un kit comercial (INV-07). Solo productos normales existentes con control de stock.</summary>
public sealed record KitComponentSummary(
    Guid ComponentProductId,
    string Code,
    string Name,
    string UnitCode,
    bool IsActive,
    bool TracksInventory,
    decimal Quantity,
    InventoryTrackingMode TrackingMode = InventoryTrackingMode.None);

/// <param name="Code">SKU (código principal en la factura).</param>
/// <param name="Barcode">Código de barras / código auxiliar; null si no tiene.</param>
/// <param name="TracksInventory">false para servicios, kits y artículos sin control de stock: no tienen saldo propio.</param>
/// <param name="Price">Precio de venta de la ficha, sin IVA.</param>
/// <param name="Cost">
/// Costo referencial de la ficha (para margen). No es el costo de inventario: el costo de una salida lo calcula
/// Inventario y lo devuelve en <see cref="InventoryMovementResult.TotalCost"/> (ACUERDO-01 y ACUERDO-02).
/// </param>
/// <param name="TrackingMode">Modo de trazabilidad individual: None, Lot o Serial (INV-06).</param>
/// <param name="IsKit">true cuando el artículo es un kit compuesto por productos normales (INV-07).</param>
/// <param name="KitComponents">Componentes requeridos por cada unidad del kit cuando <paramref name="IsKit"/> es true.</param>
public sealed record ProductSummary(
    Guid ProductId,
    string Code,
    string Name,
    bool IsService,
    string UnitCode,
    bool IsActive,
    VatTreatment VatTreatment,
    bool TracksInventory,
    string? Barcode,
    decimal Price,
    decimal? Cost,
    InventoryTrackingMode TrackingMode = InventoryTrackingMode.None,
    bool IsKit = false,
    IReadOnlyList<KitComponentSummary>? KitComponents = null);

/// <summary>
/// Existencias de un artículo en una bodega de la empresa activa. Se calculan a partir de los movimientos; nunca se digitan.
/// La cantidad disponible es <c>QuantityOnHand - QuantityReserved</c>.
/// </summary>
/// <param name="QuantityOnHand">Unidades físicas, escala 4.</param>
/// <param name="QuantityReserved">Reservas: fuera del alcance de ACUERDO-01 (#11); 0 en este incremento.</param>
public sealed record StockLevel(Guid ProductId, Guid WarehouseId, decimal QuantityOnHand, decimal QuantityReserved);

/// <summary>Tipo de movimiento. ACUERDO-01 (#11) habilita solo <see cref="Entrada"/> y <see cref="Salida"/>.</summary>
public enum InventoryMovementKind
{
    /// <summary>Ingreso de mercadería con costo (recepción de compra).</summary>
    Entrada = 1,

    /// <summary>Egreso valorado al costo promedio vigente (venta).</summary>
    Salida = 2,

    /// <summary>Reservado: fuera de ACUERDO-01; se habilita con un acuerdo posterior.</summary>
    Ajuste = 3,

    /// <summary>Reservado: fuera de ACUERDO-01; se habilita con un acuerdo posterior.</summary>
    Transferencia = 4,
}

/// <summary>Detalle de lote y fecha de caducidad asociado a una línea de movimiento o devolución (INV-06).</summary>
/// <param name="LotCode">Código del lote (normalizado en MAYÚSCULAS, máx. 40 caracteres).</param>
/// <param name="Quantity">Cantidad del lote (> 0, escala máxima 4).</param>
/// <param name="ExpirationDate">Fecha de vencimiento del lote (obligatoria al recibir un lote nuevo).</param>
public sealed record InventoryLotAllocation(string LotCode, decimal Quantity, DateOnly? ExpirationDate = null);

/// <summary>Línea de un movimiento. Un artículo aparece una sola vez por solicitud: el módulo origen agrupa sus líneas.</summary>
/// <param name="ProductId">Artículo activo de la empresa activa con <see cref="ProductSummary.TracksInventory"/> = true.</param>
/// <param name="Quantity">Mayor que cero, escala máxima 4, en la unidad del artículo.</param>
/// <param name="UnitCost">USD, escala máxima 4. Obligatorio y no negativo en una Entrada; null en una Salida (lo calcula Inventario).</param>
/// <param name="Lots">Lotes recibidos o despachados; en una Salida de producto por lote, si es null o vacío, Inventario asigna por FEFO.</param>
/// <param name="SerialNumbers">Números de serie únicos recibidos o seleccionados para despacho.</param>
public sealed record InventoryMovementLine(
    Guid ProductId,
    decimal Quantity,
    decimal? UnitCost,
    IReadOnlyList<InventoryLotAllocation>? Lots = null,
    IReadOnlyList<string>? SerialNumbers = null);

/// <summary>
/// Solicitud de movimiento de un documento de negocio. La empresa y el usuario se obtienen del ITenantContext
/// confiable del servidor; ningún DTO admite cambiar el tenant.
/// </summary>
public sealed record InventoryMovementRequest(
    string IdempotencyKey,
    string SourceModule,
    string SourceDocumentType,
    Guid SourceDocumentId,
    Guid WarehouseId,
    InventoryMovementKind Kind,
    DateOnly MovementDate,
    IReadOnlyList<InventoryMovementLine> Lines);

/// <summary>Detalle aplicado por línea de movimiento, incluyendo lotes FEFO resueltos o series procesadas.</summary>
public sealed record InventoryMovementLineResult(
    Guid ProductId,
    decimal Quantity,
    decimal UnitCost,
    decimal LineCost,
    IReadOnlyList<InventoryLotAllocation> Lots,
    IReadOnlyList<string> SerialNumbers);

/// <summary>Resultado del movimiento; no sustituye el commit global del caso de uso llamador.</summary>
public sealed record InventoryMovementResult(
    Guid MovementId,
    bool AlreadyProcessed,
    decimal TotalCost,
    IReadOnlyList<InventoryMovementLineResult>? Lines = null);

/// <summary>Consulta del catálogo de artículos de la empresa activa. Estado: implementado en INV-01.</summary>
public interface IProductCatalog
{
    Task<IReadOnlyList<ProductSummary>> GetByIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);
}

/// <summary>Bodega de la empresa activa. Cada empresa tiene una sola bodega principal (<c>IsDefault</c>).</summary>
public sealed record WarehouseSummary(Guid WarehouseId, string Code, string Name, bool IsDefault, bool IsActive);

/// <summary>
/// Consulta de existencias de la empresa activa. Sirve para mostrar disponibilidad; no garantiza el stock al
/// confirmar: eso lo valida <see cref="IInventoryMovementService"/>. Estado: implementado en INV-03 (#15).
/// </summary>
public interface IStockQueryService
{
    Task<StockLevel?> GetStockAsync(Guid productId, Guid warehouseId, CancellationToken cancellationToken);

    Task<IReadOnlyList<StockLevel>> GetStocksAsync(IReadOnlyCollection<Guid> productIds, Guid warehouseId, CancellationToken cancellationToken);

    Task<WarehouseSummary> GetDefaultWarehouseAsync(CancellationToken cancellationToken);

    Task<WarehouseSummary?> GetWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken);
}

/// <summary>
/// Único camino para que Compras y Ventas muevan stock; ningún módulo inserta en tablas de Inventario.
/// </summary>
public interface IInventoryMovementService
{
    Task<InventoryMovementResult> RegisterAsync(InventoryMovementRequest request, CancellationToken cancellationToken);
}

public sealed record InventoryReturnLine(
    Guid ProductId,
    decimal Quantity,
    IReadOnlyList<InventoryLotAllocation>? Lots = null,
    IReadOnlyList<string>? SerialNumbers = null);

public sealed record InventoryReturnRequest(
    Guid CorrectionId,
    Guid OriginalMovementId,
    string SourceModule,
    DateOnly Date,
    IReadOnlyList<InventoryReturnLine> Lines,
    bool ReturnAll = false);

/// <summary>Devuelve cantidades al costo histórico dentro de una transacción iniciada por Ventas o Compras.</summary>
public interface IInventoryReturnService
{
    Task<IReadOnlyList<Guid>> GetOriginalProductIdsAsync(Guid originalMovementId, string sourceModule, CancellationToken cancellationToken);
    Task<InventoryMovementResult> RegisterReturnAsync(InventoryReturnRequest request, CancellationToken cancellationToken);
}

/// <summary>Resumen de lista de precios comercial de la empresa activa (INV-07).</summary>
public sealed record PriceListSummary(
    Guid PriceListId,
    string Code,
    string Name,
    DateOnly? ValidFrom,
    DateOnly? ValidTo,
    bool IsActive);

/// <summary>Consulta de precio sugerido por artículo, cantidad, fecha y lista asignada al cliente.</summary>
public sealed record SuggestedPriceQuery(
    Guid ProductId,
    decimal Quantity,
    DateOnly Date,
    Guid? PriceListId = null);

/// <summary>Precio sugerido resuelto según lista vigente y tramo de cantidad, o precio base del artículo.</summary>
public sealed record SuggestedPriceResult(
    Guid ProductId,
    decimal Quantity,
    DateOnly Date,
    decimal UnitPrice,
    decimal BaseProductPrice,
    Guid? AppliedPriceListId,
    string? AppliedPriceListCode,
    string? AppliedPriceListName,
    decimal? AppliedMinQuantity);

/// <summary>Catálogo de listas de precios y resolución de precios comerciales para Ventas (INV-07).</summary>
public interface IPriceListCatalog
{
    Task<PriceListSummary?> GetByIdAsync(Guid priceListId, CancellationToken cancellationToken);

    Task<IReadOnlyList<PriceListSummary>> GetByIdsAsync(IReadOnlyCollection<Guid> priceListIds, CancellationToken cancellationToken);

    Task<SuggestedPriceResult> ResolveSuggestedPriceAsync(SuggestedPriceQuery query, CancellationToken cancellationToken);

    Task<IReadOnlyList<SuggestedPriceResult>> ResolveSuggestedPricesAsync(
        IReadOnlyCollection<SuggestedPriceQuery> queries, CancellationToken cancellationToken);
}
