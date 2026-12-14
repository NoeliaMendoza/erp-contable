using System.Globalization;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Inventory;

// Modelos del cliente para /api/v1/units, /api/v1/categories y /api/v1/products (espejo de ERP.Modules.Inventory.Dtos).

public sealed record UnitItem(Guid Id, string Code, string Name, bool IsActive)
{
    public string Display => $"{Code} — {Name}";

    public string Status => IsActive ? "Activa" : "Inactiva";

    public string ToggleLabel => IsActive ? "Desactivar" : "Activar";
}

public sealed record CategoryItem(Guid Id, string Name, bool IsActive)
{
    public string Status => IsActive ? "Activa" : "Inactiva";

    public string ToggleLabel => IsActive ? "Desactivar" : "Activar";
}

public sealed record SaveKitComponent(Guid ComponentProductId, decimal Quantity);

public sealed record KitComponentItem(
    Guid ComponentProductId,
    string Sku,
    string Name,
    string UnitCode,
    bool IsActive,
    decimal Quantity)
{
    public string Display => $"{Quantity:0.####} {UnitCode} × {Sku} — {Name}";
}

public sealed record KitComponentAvailabilityItem(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    bool IsActive,
    string TrackingMode,
    decimal RequiredQuantity,
    decimal AvailableStock,
    decimal MaxKitsByComponent,
    decimal AverageCost)
{
    public string Display =>
        $"{Sku} ({Name}): requiere {RequiredQuantity:0.####} {UnitCode} · stock {AvailableStock:0.####} · alcanza para {MaxKitsByComponent:0} kits";
}

public sealed record KitAvailability(
    Guid KitProductId,
    string Sku,
    string Name,
    string UnitCode,
    decimal Price,
    bool IsActive,
    WarehouseItem Warehouse,
    decimal MaxAvailable,
    decimal EstimatedUnitCost,
    IReadOnlyList<KitComponentAvailabilityItem> Components);

public sealed record VariantAttributeItem(string Name, string Value);

public sealed record VariantAttributeAxis(string Name, IReadOnlyList<string> Values);

public sealed record VariantItemOverride(
    IReadOnlyList<VariantAttributeItem> Attributes,
    string? Sku = null,
    string? Name = null,
    decimal? Price = null,
    decimal? Cost = null,
    string? Barcode = null,
    decimal? MinStock = null);

public sealed record GenerateVariants(
    string BaseSku,
    string BaseName,
    Guid UnitId,
    decimal Price,
    string VatTreatment,
    IReadOnlyList<VariantAttributeAxis> Attributes,
    Guid? VariantGroupId = null,
    Guid? CategoryId = null,
    string? Description = null,
    decimal? Cost = null,
    bool TracksInventory = true,
    decimal? MinStock = null,
    string? TrackingMode = null,
    IReadOnlyList<VariantItemOverride>? Overrides = null);

public sealed record GeneratedVariants(Guid VariantGroupId, IReadOnlyList<ProductItem> Variants);

public sealed record SavePriceListTier(Guid ProductId, decimal MinQuantity, decimal UnitPrice);

public sealed record SavePriceList(
    string Code,
    string Name,
    string? Description = null,
    DateOnly? ValidFrom = null,
    DateOnly? ValidTo = null,
    IReadOnlyList<SavePriceListTier>? Items = null);

public sealed record PriceListTierItem(
    Guid Id,
    Guid ProductId,
    string ProductSku,
    string ProductName,
    string UnitCode,
    decimal MinQuantity,
    decimal UnitPrice)
{
    public string Display => $"{ProductSku} — {ProductName} · desde {MinQuantity:0.####} {UnitCode}: USD {UnitPrice:0.00##}";
}

public sealed record PriceListRecord(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    DateOnly? ValidFrom,
    DateOnly? ValidTo,
    bool IsActive,
    IReadOnlyList<PriceListTierItem> Items)
{
    public string Status => IsActive ? "Activa" : "Inactiva";

    public string StatusActionLabel => IsActive ? "Desactivar" : "Activar";

    public string ValidityLabel => (ValidFrom, ValidTo) switch
    {
        (null, null) => "Vigencia abierta",
        ({ } from, null) => $"Desde {from:dd/MM/yyyy}",
        (null, { } to) => $"Hasta {to:dd/MM/yyyy}",
        ({ } from, { } to) => $"{from:dd/MM/yyyy} al {to:dd/MM/yyyy}",
    };

    public string Display => $"{Code} — {Name} ({ValidityLabel})";
}

public sealed record SuggestedPriceItem(
    Guid ProductId,
    decimal Quantity,
    DateOnly Date,
    decimal SuggestedUnitPrice,
    decimal BaseProductPrice,
    Guid? AppliedPriceListId,
    string? AppliedPriceListCode,
    string? AppliedPriceListName,
    decimal? AppliedMinQuantity);

public sealed record ProductItem(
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
    IReadOnlyList<VariantAttributeItem>? VariantAttributes = null,
    IReadOnlyList<KitComponentItem>? KitComponents = null)
{
    public string KindLabel => Kind switch
    {
        "Service" => "Servicio",
        "Kit" => "Kit",
        _ => "Producto",
    };

    public bool IsKit => Kind == "Kit";

    public bool TracksLots => TrackingMode == "Lot";

    public bool TracksSerials => TrackingMode == "Serial";

    public string VatLabel => VatOption.LabelFor(VatTreatment);

    public string CategoryLabel => CategoryName ?? "—";

    public bool HasBarcode => !string.IsNullOrWhiteSpace(Barcode);

    public string SubtitleLabel
    {
        get
        {
            var parts = new List<string> { CategoryLabel, VatLabel };
            if (HasBarcode)
            {
                parts.Add($"Cód. barras: {Barcode}");
            }

            if (VariantAttributes is { Count: > 0 })
            {
                parts.Add("Variante: " + string.Join(", ", VariantAttributes.Select(a => $"{a.Name}={a.Value}")));
            }

            if (KitComponents is { Count: > 0 })
            {
                parts.Add("Componentes: " + string.Join(", ", KitComponents.Select(c => $"{c.Quantity:0.####}×{c.Sku}")));
            }

            return string.Join(" · ", parts);
        }
    }

    public string Status => IsActive ? "Activo" : "Inactivo";
    public string StatusActionLabel => IsActive ? "Desactivar" : "Activar";
}

public sealed record SaveUnit(string Code, string Name);

public sealed record SaveCategory(string Name);

public sealed record SaveProduct(
    string Sku,
    string Name,
    string Kind,
    Guid UnitId,
    decimal Price,
    string VatTreatment,
    Guid? CategoryId,
    string? Barcode,
    string? Description,
    decimal? Cost,
    bool TracksInventory,
    decimal? MinStock,
    string TrackingMode = "None",
    IReadOnlyList<SaveKitComponent>? KitComponents = null);

/// <summary>
/// Tratamiento de IVA. El porcentaje NO se muestra ni se guarda aquí: Ventas lo resuelve con la tarifa vigente
/// a la fecha de la factura (ver docs/modulos/inventario.md).
/// </summary>
public sealed record VatOption(string Value, string Label)
{
    public static readonly IReadOnlyList<VatOption> All =
    [
        new("Standard", "Gravado (tarifa general)"),
        new("ZeroRated", "Tarifa 0 %"),
        new("Exempt", "Exento de IVA"),
        new("NotSubject", "No objeto de IVA"),
    ];

    public static string LabelFor(string? value) =>
        All.FirstOrDefault(o => o.Value == value)?.Label ?? value ?? string.Empty;
}

public sealed record ChangeStatus(bool IsActive);

// ── Bodegas, existencias y kardex (INV-03) ─────────────────────────────────────────────────────

public sealed record WarehouseItem(Guid Id, string Code, string Name, bool IsDefault, bool IsActive)
{
    public string Display => IsDefault ? $"{Name} (principal)" : IsActive ? Name : $"{Name} (inactiva)";

    public string Status => IsActive ? "Activa" : "Inactiva";

    public string ToggleLabel => IsActive ? "Desactivar" : "Activar";

    /// <summary>La bodega principal no se puede desactivar (la API lo rechaza).</summary>
    public bool CanToggle => !IsDefault || !IsActive;
}

public sealed record CreateWarehouse(string Code, string Name);

public sealed record RenameWarehouse(string Name);

public sealed record StockItem(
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
    string? Barcode = null)
{
    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");

    public string QuantityLabel => $"{QuantityOnHand.ToString("0.####", EcuadorCulture)} {UnitCode}";

    public string MinimumLabel => MinStock is { } min ? min.ToString("0.####", EcuadorCulture) : "—";

    public string TotalValueLabel => $"USD {TotalValue.ToString("N2", EcuadorCulture)}";

    public bool HasBarcode => !string.IsNullOrWhiteSpace(Barcode);

    public string BarcodeLabel => HasBarcode ? $"Cód. barras: {Barcode}" : string.Empty;

    public string Alert => BelowMinimum ? "Bajo el mínimo" : string.Empty;
}

public sealed record StockReport(WarehouseItem Warehouse, PagedResult<StockItem> Items, decimal? TotalValue = null);

public enum StockAdjustmentDirection
{
    Entrada = 1,
    Salida = 2,
}

public sealed record SaveStockAdjustment(Guid AdjustmentId, Guid WarehouseId, Guid ProductId,
    StockAdjustmentDirection Kind, DateOnly Date, decimal Quantity, decimal? UnitCost, string Reason, string OffsetAccountCode);

public sealed record SavePhysicalCount(Guid CountId, Guid WarehouseId, Guid ProductId, decimal Counted);

public sealed record ApplyPhysicalCount(DateOnly? Date, string? OffsetAccountCode, decimal? UnitCost);

public sealed record PhysicalCountItem(
    Guid Id,
    decimal Recorded,
    decimal Counted,
    decimal Difference,
    decimal UnitCost,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AppliedAt,
    Guid? AdjustmentId,
    Guid? MovementId,
    Guid? JournalEntryId,
    Guid WarehouseId = default,
    Guid ProductId = default,
    string ProductSku = "",
    string ProductName = "",
    string UnitCode = "",
    decimal? AdjustmentCost = null,
    decimal? AppliedUnitCost = null)
{
    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");

    public bool Pending => AppliedAt is null;

    public bool HasSurplus => Difference > 0m;

    public bool HasShortage => Difference < 0m;

    public bool HasDifference => Difference != 0m;

    public bool HasMovement => MovementId is not null;

    public string CreatedAtLabel => CreatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm", EcuadorCulture);

    public string RecordedLabel => FormatQuantity(Recorded, UnitCode);

    public string CountedLabel => FormatQuantity(Counted, UnitCode);

    public string DifferenceLabel => Difference switch
    {
        > 0m => $"+{Difference.ToString("0.####", EcuadorCulture)}",
        < 0m => Difference.ToString("0.####", EcuadorCulture),
        _ => "0",
    };

    public string DifferenceKindLabel => Difference switch
    {
        > 0m => "Sobrante (entrada)",
        < 0m => "Faltante (salida)",
        _ => "Sin diferencia",
    };

    public decimal EstimatedCost => decimal.Round(Math.Abs(Difference) * UnitCost, 2, MidpointRounding.AwayFromZero);

    public string CostLabel => AdjustmentCost is { } applied
        ? $"USD {applied.ToString("N2", EcuadorCulture)}"
        : HasDifference
            ? $"Est. USD {EstimatedCost.ToString("N2", EcuadorCulture)}"
            : "USD 0,00";

    public string UnitCostLabel => AppliedUnitCost is { } applied
        ? $"Costo unitario registrado USD {UnitCost.ToString("N4", EcuadorCulture)} · aplicado USD {applied.ToString("N4", EcuadorCulture)}"
        : $"Costo unitario registrado USD {UnitCost.ToString("N4", EcuadorCulture)}";

    public string StatusLabel => Pending
        ? "Pendiente de revisión"
        : HasDifference
            ? "Ajuste aplicado"
            : "Confirmado sin diferencia";

    public string TraceabilityLabel => MovementId is { } mov && AdjustmentId is { } adj && JournalEntryId is { } je
        ? $"Ajuste {adj:D} · Mov. {mov:D} · Asiento {je:D}"
        : Pending
            ? "Revise la diferencia antes de confirmar"
            : "Verificado sin movimiento";

    public string Summary =>
        $"{CreatedAtLabel} · registrado {Recorded.ToString("0.####", EcuadorCulture)} · contado {Counted.ToString("0.####", EcuadorCulture)} · diferencia {DifferenceLabel} · {StatusLabel}";

    private static string FormatQuantity(decimal value, string unitCode) =>
        string.IsNullOrWhiteSpace(unitCode)
            ? value.ToString("0.####", EcuadorCulture)
            : $"{value.ToString("0.####", EcuadorCulture)} {unitCode}";
}

public sealed record StockAdjustmentResult(Guid MovementId, Guid JournalEntryId, decimal TotalCost, bool AlreadyProcessed);

public sealed record KardexLot(string LotCode, DateOnly ExpirationDate, decimal Quantity, decimal ReceiptUnitCost);

public sealed record KardexSerial(string SerialNumber, decimal ReceiptUnitCost);

public sealed record AvailableSerials(IReadOnlyList<KardexSerial> Serials);

public sealed record FefoAllocation(string LotCode, DateOnly ExpirationDate, decimal AllocatedQuantity);

public sealed record FefoProposal(decimal AllocatedQuantity, IReadOnlyList<FefoAllocation> Allocations);

public sealed record KardexEntry(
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
    IReadOnlyList<KardexLot>? Lots = null,
    IReadOnlyList<KardexSerial>? Serials = null)
{
    public string Source => SourceModule switch
    {
        "inventory" when SourceDocumentType == "adjustment" => "Ajuste",
        "purchases" when SourceDocumentType == "stock-return" => "Devolución de compra",
        "sales" when SourceDocumentType == "stock-return" => "Devolución de venta",
        "purchases" => "Compra",
        "sales" => "Venta",
        _ => SourceModule,
    };

    public string InLabel => QuantityIn == 0 ? string.Empty : $"{QuantityIn:0.####}";

    public string OutLabel => QuantityOut == 0 ? string.Empty : $"{QuantityOut:0.####}";

    public string BalanceLabel => QuantityAfter is { } q ? $"{q:0.####}" : "—";

    public string AverageLabel => AverageCostAfter is { } c ? $"{c:0.0000}" : "—";

    public bool HasTraceability => Lots is { Count: > 0 } || Serials is { Count: > 0 };

    public string Traceability => string.Join(" · ", (Lots ?? [])
        .Select(lot => $"{lot.LotCode} × {lot.Quantity:0.####} · vence {lot.ExpirationDate:dd/MM/yyyy} · costo USD {lot.ReceiptUnitCost:0.0000}")
        .Concat((Serials ?? []).Select(serial => $"Serie {serial.SerialNumber} · costo USD {serial.ReceiptUnitCost:0.0000}")));
}

public sealed record Kardex(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    WarehouseItem Warehouse,
    decimal QuantityOnHand,
    decimal AverageCost,
    PagedResult<KardexEntry> Entries);

/// <summary>Saldo de un lote en una bodega, con su vencimiento y valor.</summary>
public sealed record StockLotItem(
    Guid Id,
    Guid WarehouseId,
    Guid ProductId,
    string LotCode,
    DateOnly ExpirationDate,
    decimal QuantityOnHand,
    bool IsExpired,
    decimal ReceiptUnitCost,
    decimal WarehouseAverageCost,
    decimal TotalValue)
{
    /// <summary>Días antes del vencimiento en los que el lote se marca «Por vencer».</summary>
    public const int ExpiringSoonDays = 30;

    public DateOnly AsOfDate { get; init; } = DateOnly.FromDateTime(DateTime.Today);

    public bool IsExpiringSoon => !IsExpired && ExpirationDate <= AsOfDate.AddDays(ExpiringSoonDays);

    public bool IsCurrent => !IsExpired && !IsExpiringSoon;

    public string StatusLabel => IsExpired ? "Vencido" : IsExpiringSoon ? "Por vencer" : "Vigente";

    public string ExpirationLabel => ExpirationDate.ToString("dd/MM/yyyy", InventoryFormats.Ecuador);

    public string QuantityLabel => QuantityOnHand.ToString("#,##0.####", InventoryFormats.Ecuador);

    public string CostLabel => ReceiptUnitCost.ToString("N4", InventoryFormats.Ecuador);

    public string ValueLabel => TotalValue.ToString("N2", InventoryFormats.Ecuador);
}

public sealed record ProductLots(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    string TrackingMode,
    WarehouseItem Warehouse,
    DateOnly AsOfDate,
    decimal WarehouseAverageCost,
    IReadOnlyList<StockLotItem> Lots);

/// <summary>Serie registrada de un artículo, con su bodega y estado.</summary>
public sealed record ProductSerialItem(
    Guid Id,
    Guid ProductId,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    string SerialNumber,
    string Status,
    decimal ReceiptUnitCost,
    decimal WarehouseAverageCost)
{
    public bool IsAvailable => Status == "Available";

    public string StatusLabel => Status switch
    {
        "Available" => "Disponible",
        "Sold" => "Vendida",
        "ReturnedToSupplier" => "Devuelta al proveedor",
        _ => Status,
    };

    public string CostLabel => ReceiptUnitCost.ToString("N4", InventoryFormats.Ecuador);
}

public sealed record ProductSerials(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    string TrackingMode,
    WarehouseItem? Warehouse,
    IReadOnlyList<ProductSerialItem> Serials);

/// <summary>Formato es-EC para montos y cantidades de Inventario.</summary>
internal static class InventoryFormats
{
    public static readonly System.Globalization.CultureInfo Ecuador = System.Globalization.CultureInfo.GetCultureInfo("es-EC");
}

/// <summary>Cliente del catálogo de Inventario. Usa el cliente HTTP común (sesión, empresa y errores).</summary>
public sealed class InventoryApi(ErpApiClient api)
{
    public Task<PagedResult<UnitItem>> ListUnitsAsync(int page, int pageSize, string? search, bool? isActive, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<UnitItem>>($"api/v1/units?{Query(page, pageSize, search, isActive, null)}", ct);

    public Task<UnitItem> CreateUnitAsync(SaveUnit request, CancellationToken ct = default) =>
        api.SendJsonAsync<UnitItem>(HttpMethod.Post, "api/v1/units", request, ct);

    public Task<UnitItem> UpdateUnitAsync(Guid id, SaveUnit request, CancellationToken ct = default) =>
        api.SendJsonAsync<UnitItem>(HttpMethod.Put, $"api/v1/units/{id}", request, ct);

    public Task<UnitItem> SetUnitStatusAsync(Guid id, bool isActive, CancellationToken ct = default) =>
        api.SendJsonAsync<UnitItem>(HttpMethod.Patch, $"api/v1/units/{id}/status", new ChangeStatus(isActive), ct);

    public Task<PagedResult<CategoryItem>> ListCategoriesAsync(int page, int pageSize, string? search, bool? isActive, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<CategoryItem>>($"api/v1/categories?{Query(page, pageSize, search, isActive, null)}", ct);

    public Task<CategoryItem> CreateCategoryAsync(SaveCategory request, CancellationToken ct = default) =>
        api.SendJsonAsync<CategoryItem>(HttpMethod.Post, "api/v1/categories", request, ct);

    public Task<CategoryItem> UpdateCategoryAsync(Guid id, SaveCategory request, CancellationToken ct = default) =>
        api.SendJsonAsync<CategoryItem>(HttpMethod.Put, $"api/v1/categories/{id}", request, ct);

    public Task<CategoryItem> SetCategoryStatusAsync(Guid id, bool isActive, CancellationToken ct = default) =>
        api.SendJsonAsync<CategoryItem>(HttpMethod.Patch, $"api/v1/categories/{id}/status", new ChangeStatus(isActive), ct);

    public Task<PagedResult<ProductItem>> ListProductsAsync(
        int page, int pageSize, string? search, string? kind, bool? isActive, Guid? categoryId = null, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<ProductItem>>($"api/v1/products?{Query(page, pageSize, search, isActive, kind, categoryId)}", ct);

    public Task<ProductItem> CreateProductAsync(SaveProduct request, CancellationToken ct = default) =>
        api.SendJsonAsync<ProductItem>(HttpMethod.Post, "api/v1/products", request, ct);

    public Task<ProductItem> UpdateProductAsync(Guid id, SaveProduct request, CancellationToken ct = default) =>
        api.SendJsonAsync<ProductItem>(HttpMethod.Put, $"api/v1/products/{id}", request, ct);

    public Task<ProductItem> SetProductStatusAsync(Guid id, bool isActive, CancellationToken ct = default) =>
        api.SendJsonAsync<ProductItem>(HttpMethod.Patch, $"api/v1/products/{id}/status", new ChangeStatus(isActive), ct);

    public Task<KitAvailability> GetKitAvailabilityAsync(Guid kitId, Guid? warehouseId = null, CancellationToken ct = default)
    {
        var query = warehouseId is { } wid ? $"?warehouseId={wid:D}" : string.Empty;
        return api.GetAsync<KitAvailability>($"api/v1/products/{kitId:D}/kit-availability{query}", ct);
    }

    public Task<GeneratedVariants> GenerateVariantsAsync(GenerateVariants request, CancellationToken ct = default) =>
        api.SendJsonAsync<GeneratedVariants>(HttpMethod.Post, "api/v1/products/variants/generate", request, ct);

    public Task<PagedResult<PriceListRecord>> ListPriceListsAsync(
        int page, int pageSize, string? search, bool? isActive, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<PriceListRecord>>($"api/v1/price-lists?{Query(page, pageSize, search, isActive, null)}", ct);

    public Task<PriceListRecord> GetPriceListAsync(Guid id, CancellationToken ct = default) =>
        api.GetAsync<PriceListRecord>($"api/v1/price-lists/{id:D}", ct);

    public Task<PriceListRecord> CreatePriceListAsync(SavePriceList request, CancellationToken ct = default) =>
        api.SendJsonAsync<PriceListRecord>(HttpMethod.Post, "api/v1/price-lists", request, ct);

    public Task<PriceListRecord> UpdatePriceListAsync(Guid id, SavePriceList request, CancellationToken ct = default) =>
        api.SendJsonAsync<PriceListRecord>(HttpMethod.Put, $"api/v1/price-lists/{id:D}", request, ct);

    public Task<PriceListRecord> SetPriceListStatusAsync(Guid id, bool isActive, CancellationToken ct = default) =>
        api.SendJsonAsync<PriceListRecord>(HttpMethod.Patch, $"api/v1/price-lists/{id:D}/status", new ChangeStatus(isActive), ct);

    public Task<SuggestedPriceItem> GetSuggestedPriceAsync(
        Guid productId, decimal quantity, Guid? priceListId, DateOnly? date = null, CancellationToken ct = default)
    {
        var query = $"api/v1/price-lists/suggested-price?productId={productId:D}&quantity={quantity.ToString(CultureInfo.InvariantCulture)}";
        if (priceListId is { } lid)
        {
            query += $"&priceListId={lid:D}";
        }

        if (date is { } d)
        {
            query += $"&date={d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        }

        return api.GetAsync<SuggestedPriceItem>(query, ct);
    }

    public Task<List<WarehouseItem>> ListWarehousesAsync(CancellationToken ct = default) =>
        api.GetAsync<List<WarehouseItem>>("api/v1/warehouses", ct);

    public Task<WarehouseItem> CreateWarehouseAsync(CreateWarehouse request, CancellationToken ct = default) =>
        api.SendJsonAsync<WarehouseItem>(HttpMethod.Post, "api/v1/warehouses", request, ct);

    public Task<WarehouseItem> RenameWarehouseAsync(Guid id, RenameWarehouse request, CancellationToken ct = default) =>
        api.SendJsonAsync<WarehouseItem>(HttpMethod.Put, $"api/v1/warehouses/{id:D}", request, ct);

    public Task<WarehouseItem> SetWarehouseStatusAsync(Guid id, bool isActive, CancellationToken ct = default) =>
        api.SendJsonAsync<WarehouseItem>(HttpMethod.Patch, $"api/v1/warehouses/{id:D}/status", new ChangeStatus(isActive), ct);

    public Task<PagedResult<PhysicalCountItem>> GetPhysicalCountsAsync(
        Guid warehouseId,
        Guid? productId,
        int page,
        int pageSize = 10,
        bool? pending = null,
        CancellationToken ct = default)
    {
        var query = $"api/v1/stock/physical-counts?warehouseId={warehouseId:D}&page={page}&pageSize={pageSize}";
        if (productId is { } pid)
        {
            query += $"&productId={pid:D}";
        }

        if (pending is not null)
        {
            query += "&pending=" + (pending.Value ? "true" : "false");
        }

        return api.GetAsync<PagedResult<PhysicalCountItem>>(query, ct);
    }

    public Task<PhysicalCountItem> GetPhysicalCountAsync(Guid id, CancellationToken ct = default) =>
        api.GetAsync<PhysicalCountItem>($"api/v1/stock/physical-counts/{id:D}", ct);

    public Task<PhysicalCountItem> RegisterPhysicalCountAsync(SavePhysicalCount request, CancellationToken ct = default) =>
        api.SendJsonAsync<PhysicalCountItem>(HttpMethod.Post, "api/v1/stock/physical-counts", request, ct);

    public Task<PhysicalCountItem> ApplyPhysicalCountAsync(Guid id, ApplyPhysicalCount request, CancellationToken ct = default) =>
        api.SendJsonAsync<PhysicalCountItem>(HttpMethod.Post, $"api/v1/stock/physical-counts/{id:D}/apply", request, ct);

    public Task<StockAdjustmentResult> RegisterAdjustmentAsync(SaveStockAdjustment request, CancellationToken ct = default) =>
        api.SendJsonAsync<StockAdjustmentResult>(HttpMethod.Post, "api/v1/stock/adjustments", request, ct);

    public Task<StockReport> GetStockAsync(Guid? warehouseId, int page, int pageSize, string? search,
        bool? belowMinimum = null, CancellationToken ct = default)
    {
        var query = $"api/v1/stock?{Query(page, pageSize, search, true, null)}{WarehouseQuery(warehouseId)}";
        if (belowMinimum == true)
        {
            query += "&belowMinimum=true";
        }

        return api.GetAsync<StockReport>(query, ct);
    }

    public Task<Kardex> GetKardexAsync(Guid productId, Guid? warehouseId, int page, int pageSize, Guid? movementId = null,
        CancellationToken ct = default)
    {
        var query = $"api/v1/products/{productId:D}/kardex?page={page}&pageSize={pageSize}{WarehouseQuery(warehouseId)}";
        if (movementId is { } id)
        {
            query += $"&movementId={id:D}";
        }

        return api.GetAsync<Kardex>(query, ct);
    }

    public Task<ProductLots> GetLotsAsync(Guid productId, Guid? warehouseId, bool onlyAvailable, CancellationToken ct = default) =>
        api.GetAsync<ProductLots>(
            $"api/v1/products/{productId:D}/lots?onlyAvailable={(onlyAvailable ? "true" : "false")}{WarehouseQuery(warehouseId)}", ct);

    public Task<ProductSerials> GetSerialsAsync(Guid productId, Guid? warehouseId, string? status, CancellationToken ct = default)
    {
        var query = $"api/v1/products/{productId:D}/serials?{WarehouseQuery(warehouseId).TrimStart('&')}";
        if (!string.IsNullOrEmpty(status))
        {
            query += $"&status={Uri.EscapeDataString(status)}";
        }

        return api.GetAsync<ProductSerials>(query, ct);
    }

    public Task<AvailableSerials> GetAvailableSerialsAsync(Guid productId, Guid warehouseId) =>
        api.GetAsync<AvailableSerials>($"api/v1/products/{productId:D}/serials?warehouseId={warehouseId:D}&status=Available");

    public Task<FefoProposal> ProposeFefoAsync(Guid productId, Guid warehouseId, decimal quantity)
    {
        var formattedQuantity = quantity.ToString(CultureInfo.InvariantCulture);
        return api.GetAsync<FefoProposal>($"api/v1/products/{productId:D}/fefo?warehouseId={warehouseId:D}&quantity={formattedQuantity}");
    }

    private static string WarehouseQuery(Guid? warehouseId) => warehouseId is { } id ? $"&warehouseId={id:D}" : string.Empty;

    internal static string Query(int page, int pageSize, string? search, bool? isActive, string? kind, Guid? categoryId = null)
    {
        var parts = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(search))
        {
            parts.Add("search=" + Uri.EscapeDataString(search.Trim()));
        }

        if (isActive is not null)
        {
            parts.Add("isActive=" + (isActive.Value ? "true" : "false"));
        }

        if (!string.IsNullOrWhiteSpace(kind))
        {
            parts.Add("kind=" + Uri.EscapeDataString(kind));
        }

        if (categoryId is not null)
        {
            parts.Add("categoryId=" + categoryId.Value.ToString("D"));
        }

        return string.Join('&', parts);
    }
}
