using System.Text.Json.Serialization;

namespace ERP.Modules.Inventory.Dtos;

// ── Kits, variantes y listas de precios (INV-07) ───────────────────────────────────────────────

public sealed record SaveKitComponentRequest(
    [property: JsonRequired] Guid ComponentProductId,
    [property: JsonRequired] decimal Quantity);

public sealed record KitComponentResponse(
    Guid ComponentProductId,
    string Sku,
    string Name,
    string UnitCode,
    bool IsActive,
    decimal Quantity);

public sealed record KitComponentAvailabilityResponse(
    Guid ProductId,
    string Sku,
    string Name,
    string UnitCode,
    bool IsActive,
    string TrackingMode,
    decimal RequiredQuantity,
    decimal AvailableStock,
    decimal MaxKitsByComponent,
    decimal AverageCost);

public sealed record KitAvailabilityResponse(
    Guid KitProductId,
    string Sku,
    string Name,
    string UnitCode,
    decimal Price,
    bool IsActive,
    WarehouseResponse Warehouse,
    decimal MaxAvailable,
    decimal EstimatedUnitCost,
    IReadOnlyList<KitComponentAvailabilityResponse> Components);

public sealed record ProductVariantAttributeDto(
    string Name,
    string Value);

public sealed record VariantAttributeAxisRequest(
    string Name,
    IReadOnlyList<string> Values);

public sealed record VariantItemOverrideRequest(
    IReadOnlyList<ProductVariantAttributeDto> Attributes,
    string? Sku = null,
    string? Name = null,
    decimal? Price = null,
    decimal? Cost = null,
    string? Barcode = null,
    decimal? MinStock = null);

public sealed record GenerateVariantsRequest(
    string BaseSku,
    string BaseName,
    [property: JsonRequired] Guid UnitId,
    [property: JsonRequired] decimal Price,
    string? VatTreatment,
    IReadOnlyList<VariantAttributeAxisRequest> Attributes,
    Guid? VariantGroupId = null,
    Guid? CategoryId = null,
    string? Description = null,
    decimal? Cost = null,
    bool TracksInventory = true,
    decimal? MinStock = null,
    string? TrackingMode = null,
    IReadOnlyList<VariantItemOverrideRequest>? Overrides = null);

public sealed record GeneratedVariantsResponse(
    Guid VariantGroupId,
    IReadOnlyList<ProductResponse> Variants);

public sealed record SavePriceListTierRequest(
    [property: JsonRequired] Guid ProductId,
    [property: JsonRequired] decimal MinQuantity,
    [property: JsonRequired] decimal UnitPrice);

public sealed record SavePriceListRequest(
    string Code,
    string Name,
    string? Description = null,
    DateOnly? ValidFrom = null,
    DateOnly? ValidTo = null,
    IReadOnlyList<SavePriceListTierRequest>? Items = null);

public sealed record PriceListTierResponse(
    Guid Id,
    Guid ProductId,
    string ProductSku,
    string ProductName,
    string UnitCode,
    decimal MinQuantity,
    decimal UnitPrice);

public sealed record PriceListResponse(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    DateOnly? ValidFrom,
    DateOnly? ValidTo,
    bool IsActive,
    IReadOnlyList<PriceListTierResponse> Items);

public sealed record SuggestedPriceResponse(
    Guid ProductId,
    decimal Quantity,
    DateOnly Date,
    decimal SuggestedUnitPrice,
    decimal BaseProductPrice,
    Guid? AppliedPriceListId,
    string? AppliedPriceListCode,
    string? AppliedPriceListName,
    decimal? AppliedMinQuantity);
