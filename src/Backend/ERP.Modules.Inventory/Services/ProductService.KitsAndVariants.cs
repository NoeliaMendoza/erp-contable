using System.Text;
using ERP.BuildingBlocks.Domain;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

public sealed partial class ProductService
{
    private const int MaxGeneratedVariantsPerBatch = 200;
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    public Task<KitAvailabilityResponse> GetKitAvailabilityAsync(
        Guid kitId, Guid? warehouseId, DateOnly? asOf, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var kit = await (
                    from p in db.Products.AsNoTracking()
                    join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
                    where p.Id == kitId
                    select new { Product = p, UnitCode = u.Code })
                .SingleOrDefaultAsync(ct)
                ?? throw new NotFoundException("Artículo", kitId);

            if (kit.Product.Kind != ProductKind.Kit)
            {
                throw new DomainException("product_not_a_kit", "La consulta de disponibilidad por componentes solo aplica a kits.");
            }

            var warehouse = warehouseId is { } wid
                ? await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == wid, ct)
                    ?? throw new NotFoundException("Bodega", wid)
                : await InventoryStockService.EnsureDefaultWarehouseAsync(db, tenant, clock, ct);

            var referenceDate = asOf ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), EcuadorTimeZone).DateTime);
            var rawComponents = await (
                    from c in db.ProductKitComponents.AsNoTracking()
                    join cp in db.Products.AsNoTracking() on c.ComponentProductId equals cp.Id
                    join cu in db.Units.AsNoTracking() on cp.UnitId equals cu.Id
                    join sb in db.StockBalances.AsNoTracking().Where(s => s.WarehouseId == warehouse.Id)
                        on cp.Id equals sb.ProductId into balances
                    from sb in balances.DefaultIfEmpty()
                    where c.KitProductId == kitId
                    orderby cp.Sku
                    select new
                    {
                        c.Quantity,
                        Component = cp,
                        UnitCode = cu.Code,
                        OnHand = sb == null ? 0m : sb.QuantityOnHand,
                        Reserved = sb == null ? 0m : sb.QuantityReserved,
                        AverageCost = sb == null ? 0m : sb.AverageCost,
                    })
                .ToListAsync(ct);

            var lotTrackedIds = rawComponents
                .Where(c => c.Component.TrackingMode == InventoryTrackingMode.Lot)
                .Select(c => c.Component.Id)
                .ToArray();
            Dictionary<Guid, decimal> validLotStock = [];
            if (lotTrackedIds.Length > 0)
            {
                validLotStock = await db.StockLotBalances.AsNoTracking()
                    .Where(l => l.WarehouseId == warehouse.Id
                        && lotTrackedIds.Contains(l.ProductId)
                        && l.QuantityOnHand > 0m
                        && l.ExpirationDate >= referenceDate)
                    .GroupBy(l => l.ProductId)
                    .Select(g => new { ProductId = g.Key, Available = g.Sum(x => x.QuantityOnHand) })
                    .ToDictionaryAsync(x => x.ProductId, x => x.Available, ct);
            }

            var components = rawComponents.Select(c =>
            {
                var balanceAvailable = Math.Max(0m, c.OnHand - c.Reserved);
                var available = c.Component.TrackingMode == InventoryTrackingMode.Lot
                    ? Math.Min(balanceAvailable, validLotStock.GetValueOrDefault(c.Component.Id))
                    : balanceAvailable;
                var canDispatch = c.Component.IsActive && c.Component.TracksInventory
                    && c.Component.TrackingMode != InventoryTrackingMode.Serial;
                var maxByComponent = canDispatch ? Math.Floor(available / c.Quantity) : 0m;
                return new KitComponentAvailabilityResponse(
                    c.Component.Id,
                    c.Component.Sku,
                    c.Component.Name,
                    c.UnitCode,
                    c.Component.IsActive,
                    c.Component.TrackingMode.ToString(),
                    c.Quantity,
                    available,
                    maxByComponent,
                    c.AverageCost);
            }).ToList();

            var maxAvailable = !kit.Product.IsActive || components.Count == 0 || components.Any(c => !c.IsActive)
                ? 0m
                : components.Min(c => c.MaxKitsByComponent);
            var estimatedUnitCost = decimal.Round(
                components.Sum(c => c.RequiredQuantity * c.AverageCost),
                StockBalance.CostScale,
                MidpointRounding.AwayFromZero);

            return new KitAvailabilityResponse(
                kit.Product.Id,
                kit.Product.Sku,
                kit.Product.Name,
                kit.UnitCode,
                kit.Product.Price,
                kit.Product.IsActive,
                WarehouseService.ToResponse(warehouse),
                maxAvailable,
                estimatedUnitCost,
                components);
        }, cancellationToken);

    public Task<GeneratedVariantsResponse> GenerateVariantsAsync(GenerateVariantsRequest request, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var tenantId = tenant.RequireTenantId();
            var unit = await RequireAssignableUnitAsync(request.UnitId, currentUnitId: null, ct);
            var category = await RequireAssignableCategoryAsync(request.CategoryId, currentCategoryId: null, ct);
            var vat = ParseVat(request.VatTreatment);
            var trackingMode = ParseTrackingMode(request.TrackingMode);
            var baseSku = Product.NormalizeSku(request.BaseSku);
            var baseName = (request.BaseName ?? string.Empty).Trim();
            if (baseName.Length is 0 or > Product.NameMaxLength)
            {
                throw new DomainException("product_name_invalid", $"El nombre base debe tener entre 1 y {Product.NameMaxLength} caracteres.");
            }

            if (request.Attributes is not { Count: > 0 })
            {
                throw new DomainException("variant_attributes_required", "Seleccione al menos un atributo con valores para generar variantes.");
            }

            var axes = NormalizeAxes(request.Attributes);
            var combinations = BuildCombinations(axes);
            var groupId = request.VariantGroupId is { } gid && gid != Guid.Empty ? gid : Guid.CreateVersion7();

            var groupLock = $"{tenantId:D}|inventory:variant-group|{groupId:D}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({groupLock}, 0))", ct);
            var existingGroupCombinations = await LoadExistingVariantKeysAsync(groupId, ct);
            var overridesByKey = IndexOverrides(request.Overrides, axes.Select(a => a.Name).ToArray());

            var nowUtc = clock.GetUtcNow();
            var createdProducts = new List<Product>(combinations.Count);
            var createdAttributes = new List<ProductVariantAttribute>(combinations.Count * axes.Count);
            var responseList = new List<ProductResponse>(combinations.Count);
            var seenSkus = new HashSet<string>(StringComparer.Ordinal);
            var seenBarcodes = new HashSet<string>(StringComparer.Ordinal);

            foreach (var combination in combinations)
            {
                var key = BuildCombinationKey(combination);
                if (!existingGroupCombinations.Add(key))
                {
                    throw new ConflictException("variant_combination_duplicated",
                        "Ya existe una variante con la misma combinación de atributos en este grupo.");
                }

                overridesByKey.TryGetValue(key, out var itemOverride);
                var defaultSuffix = string.Join('-', combination.Select(a => SlugifyCode(a.Value)));
                var defaultLabel = string.Join(" / ", combination.Select(a => a.Value));
                var rawSku = string.IsNullOrWhiteSpace(itemOverride?.Sku)
                    ? $"{baseSku}-{defaultSuffix}"
                    : itemOverride.Sku;
                var rawName = string.IsNullOrWhiteSpace(itemOverride?.Name)
                    ? $"{baseName} ({defaultLabel})"
                    : itemOverride.Name;

                var productData = new ProductData(
                    rawSku,
                    rawName,
                    ProductKind.Product,
                    unit.Id,
                    itemOverride?.Price ?? request.Price,
                    vat,
                    category?.Id,
                    itemOverride?.Barcode,
                    request.Description,
                    itemOverride?.Cost ?? request.Cost,
                    request.TracksInventory,
                    itemOverride?.MinStock ?? request.MinStock,
                    request.TracksInventory ? trackingMode : InventoryTrackingMode.None,
                    groupId);

                var product = Product.Create(Guid.CreateVersion7(), tenantId, productData, nowUtc, tenant.UserId);
                if (!seenSkus.Add(product.Sku))
                {
                    throw DuplicateSku(product.Sku);
                }

                if (product.Barcode is not null && !seenBarcodes.Add(product.Barcode))
                {
                    throw DuplicateBarcode(product.Barcode);
                }

                var attrEntities = combination
                    .Select(attr => ProductVariantAttribute.Create(tenantId, product.Id, attr.Name, attr.Value))
                    .ToList();
                var attrDtos = attrEntities
                    .Select(attr => new ProductVariantAttributeDto(attr.AttributeName, attr.AttributeValue))
                    .ToList();

                createdProducts.Add(product);
                createdAttributes.AddRange(attrEntities);
                responseList.Add(ToResponse(product, unit, category, attrDtos, kitComponents: null));
            }

            var requestedSkus = seenSkus.ToArray();
            var conflictingSku = await db.Products.AsNoTracking()
                .Where(p => requestedSkus.Contains(p.Sku))
                .Select(p => p.Sku)
                .FirstOrDefaultAsync(ct);
            if (conflictingSku is not null)
            {
                throw DuplicateSku(conflictingSku);
            }

            if (seenBarcodes.Count > 0)
            {
                var requestedBarcodes = seenBarcodes.ToArray();
                var conflictingBarcode = await db.Products.AsNoTracking()
                    .Where(p => p.Barcode != null && requestedBarcodes.Contains(p.Barcode))
                    .Select(p => p.Barcode!)
                    .FirstOrDefaultAsync(ct);
                if (conflictingBarcode is not null)
                {
                    throw DuplicateBarcode(conflictingBarcode);
                }
            }

            db.Products.AddRange(createdProducts);
            db.ProductVariantAttributes.AddRange(createdAttributes);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (UniqueViolation.Is(ex))
            {
                var constraint = UniqueViolation.Constraint(ex);
                if (constraint == BarcodeIndex)
                {
                    throw new ConflictException("product_barcode_duplicated", "Uno de los códigos de barras ya está registrado en esta empresa.");
                }

                throw new ConflictException("product_sku_duplicated", "Uno de los SKU generados ya existe en esta empresa.");
            }

            return new GeneratedVariantsResponse(groupId, responseList);
        }, cancellationToken);

    private async Task ValidateKindTransitionAsync(
        Product product,
        ProductKind nextKind,
        IReadOnlyList<SaveKitComponentRequest>? nextComponents,
        CancellationToken ct)
    {
        if (product.Kind == nextKind)
        {
            return;
        }

        if (product.Kind == ProductKind.Product)
        {
            if (await db.InventoryMovementLines.AsNoTracking().AnyAsync(l => l.ProductId == product.Id, ct))
            {
                throw new ConflictException("product_kind_locked_has_movements",
                    "No se puede cambiar el tipo de un producto que ya registra movimientos de inventario.");
            }

            var parentKits = await db.ProductKitComponents.AsNoTracking()
                .Where(c => c.ComponentProductId == product.Id)
                .Select(c => c.KitProductId)
                .ToListAsync(ct);
            if (parentKits.Count > 0)
            {
                if (nextKind == ProductKind.Kit
                    && nextComponents is { Count: > 0 }
                    && nextComponents.Any(c => c is not null && parentKits.Contains(c.ComponentProductId)))
                {
                    throw new DomainException("kit_cycle_detected",
                        "La composición genera un ciclo entre kits.");
                }

                throw new ConflictException("product_used_in_kit",
                    "Este producto ya es componente de un kit existente y no puede convertirse en kit ni en servicio.");
            }
        }
    }

    private async Task<IReadOnlyList<KitComponentResponse>?> SyncKitComponentsAsync(
        Guid tenantId,
        Product product,
        IReadOnlyList<SaveKitComponentRequest>? requestedComponents,
        HashSet<Guid> existingComponentIds,
        bool isCreate,
        CancellationToken ct)
    {
        if (product.Kind != ProductKind.Kit)
        {
            if (requestedComponents is { Count: > 0 })
            {
                throw new DomainException("product_components_only_for_kit",
                    "Solo los artículos de tipo Kit admiten componentes.");
            }

            return null;
        }

        if (requestedComponents is not { Count: > 0 })
        {
            throw new DomainException("kit_components_required",
                "Un kit debe incluir al menos un producto componente con cantidad mayor que cero.");
        }

        var seenComponents = new HashSet<Guid>();
        var entities = new List<ProductKitComponent>(requestedComponents.Count);
        foreach (var req in requestedComponents)
        {
            if (req is null)
            {
                throw new DomainException("kit_component_invalid", "Indique un componente válido.");
            }

            var entity = ProductKitComponent.Create(tenantId, product.Id, req.ComponentProductId, req.Quantity);
            if (!seenComponents.Add(entity.ComponentProductId))
            {
                throw new DomainException("kit_component_duplicated",
                    "Cada producto componente debe figurar una sola vez dentro del mismo kit.");
            }

            entities.Add(entity);
        }

        var componentIds = seenComponents.ToArray();
        await db.Database.ExecuteSqlAsync($"""
            SELECT id FROM inventory.products WHERE tenant_id = {product.TenantId} AND id = ANY({componentIds})
            ORDER BY id FOR SHARE
            """, ct);
        var catalogRows = await (
                from p in db.Products.AsNoTracking()
                join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
                where componentIds.Contains(p.Id)
                select new { Product = p, UnitCode = u.Code })
            .ToDictionaryAsync(x => x.Product.Id, ct);

        foreach (var entity in entities)
        {
            if (!catalogRows.TryGetValue(entity.ComponentProductId, out var row))
            {
                throw new DomainException("kit_component_not_available",
                    "Uno o más componentes seleccionados no existen en esta empresa.");
            }

            if (row.Product.Kind == ProductKind.Kit)
            {
                if (await ReachesKitAsync(row.Product.Id, product.Id, ct))
                {
                    throw new DomainException("kit_cycle_detected",
                        $"El componente '{row.Product.Sku}' genera una referencia cíclica con este kit.");
                }

                throw new DomainException("kit_nested_not_allowed",
                    $"El artículo '{row.Product.Sku}' es un kit; un kit solo puede componerse de productos normales.");
            }

            if (row.Product.Kind != ProductKind.Product || !row.Product.TracksInventory)
            {
                throw new DomainException("kit_component_not_trackable",
                    $"El artículo '{row.Product.Sku}' no es un producto con control de inventario.");
            }

            if (row.Product.TrackingMode == InventoryTrackingMode.Serial)
            {
                throw new DomainException("kit_component_serial_not_supported",
                    $"El artículo '{row.Product.Sku}' controla números de serie individuales y debe venderse por separado.");
            }

            if (!row.Product.IsActive && (isCreate || !existingComponentIds.Contains(row.Product.Id)))
            {
                throw new DomainException("kit_component_inactive",
                    $"El componente '{row.Product.Sku}' está inactivo. Seleccione productos activos.");
            }
        }

        db.ProductKitComponents.AddRange(entities);
        return entities
            .OrderBy(e => catalogRows[e.ComponentProductId].Product.Sku, StringComparer.Ordinal)
            .Select(e =>
            {
                var row = catalogRows[e.ComponentProductId];
                return new KitComponentResponse(
                    row.Product.Id,
                    row.Product.Sku,
                    row.Product.Name,
                    row.UnitCode,
                    row.Product.IsActive,
                    e.Quantity);
            })
            .ToList();
    }

    private async Task<bool> ReachesKitAsync(Guid startKitId, Guid targetKitId, CancellationToken ct)
    {
        var visited = new HashSet<Guid> { startKitId };
        var frontier = new Queue<Guid>();
        frontier.Enqueue(startKitId);

        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            if (current == targetKitId)
            {
                return true;
            }

            var children = await db.ProductKitComponents.AsNoTracking()
                .Where(c => c.KitProductId == current)
                .Select(c => c.ComponentProductId)
                .ToListAsync(ct);
            foreach (var child in children)
            {
                if (child == targetKitId)
                {
                    return true;
                }

                if (visited.Add(child))
                {
                    frontier.Enqueue(child);
                }
            }
        }

        return false;
    }

    private async Task<(
        Dictionary<Guid, IReadOnlyList<ProductVariantAttributeDto>> VariantsByProduct,
        Dictionary<Guid, IReadOnlyList<KitComponentResponse>> ComponentsByKit)> LoadCatalogMetadataAsync(
        Guid[] productIds,
        CancellationToken ct)
    {
        if (productIds.Length == 0)
        {
            return ([], []);
        }

        var variantRows = await db.ProductVariantAttributes.AsNoTracking()
            .Where(a => productIds.Contains(a.ProductId))
            .OrderBy(a => a.AttributeName)
            .ToListAsync(ct);
        var variantsByProduct = variantRows
            .GroupBy(a => a.ProductId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<ProductVariantAttributeDto>)g
                    .Select(a => new ProductVariantAttributeDto(a.AttributeName, a.AttributeValue))
                    .ToList());

        var kitRows = await (
                from c in db.ProductKitComponents.AsNoTracking()
                join cp in db.Products.AsNoTracking() on c.ComponentProductId equals cp.Id
                join cu in db.Units.AsNoTracking() on cp.UnitId equals cu.Id
                where productIds.Contains(c.KitProductId)
                orderby cp.Sku
                select new
                {
                    c.KitProductId,
                    Item = new KitComponentResponse(cp.Id, cp.Sku, cp.Name, cu.Code, cp.IsActive, c.Quantity),
                })
            .ToListAsync(ct);
        var componentsByKit = kitRows
            .GroupBy(x => x.KitProductId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<KitComponentResponse>)g.Select(x => x.Item).ToList());

        return (variantsByProduct, componentsByKit);
    }

    private async Task<HashSet<string>> LoadExistingVariantKeysAsync(Guid groupId, CancellationToken ct)
    {
        var existingRows = await (
                from p in db.Products.AsNoTracking()
                join a in db.ProductVariantAttributes.AsNoTracking() on p.Id equals a.ProductId
                where p.VariantGroupId == groupId
                select new { p.Id, a.AttributeName, a.AttributeValue })
            .ToListAsync(ct);

        return existingRows
            .GroupBy(r => r.Id)
            .Select(g => BuildCombinationKey(g.Select(x => (x.AttributeName, x.AttributeValue))))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static List<(string Name, List<string> Values)> NormalizeAxes(IReadOnlyList<VariantAttributeAxisRequest> rawAxes)
    {
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string Name, List<string> Values)>(rawAxes.Count);
        foreach (var axis in rawAxes)
        {
            if (axis is null)
            {
                throw new DomainException("variant_attribute_invalid", "Indique un atributo válido.");
            }

            var name = ProductVariantAttribute.NormalizePart(
                axis.Name, ProductVariantAttribute.NameMaxLength, "variant_attribute_name_invalid", "El nombre del atributo");
            if (!seenNames.Add(name))
            {
                throw new DomainException("variant_attribute_duplicated", $"El atributo '{name}' está repetido.");
            }

            if (axis.Values is not { Count: > 0 })
            {
                throw new DomainException("variant_attribute_values_required", $"Indique al menos un valor para el atributo '{name}'.");
            }

            var seenValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var values = new List<string>(axis.Values.Count);
            foreach (var rawVal in axis.Values)
            {
                var val = ProductVariantAttribute.NormalizePart(
                    rawVal, ProductVariantAttribute.ValueMaxLength, "variant_attribute_value_invalid", $"El valor de '{name}'");
                if (!seenValues.Add(val))
                {
                    throw new DomainException("variant_attribute_value_duplicated",
                        $"El valor '{val}' está repetido en el atributo '{name}'.");
                }

                values.Add(val);
            }

            result.Add((name, values));
        }

        return result;
    }

    private static List<List<(string Name, string Value)>> BuildCombinations(List<(string Name, List<string> Values)> axes)
    {
        var total = 1L;
        foreach (var (_, values) in axes)
        {
            total *= values.Count;
            if (total > MaxGeneratedVariantsPerBatch)
            {
                throw new DomainException("variant_combinations_limit_exceeded",
                    $"Se admite generar hasta {MaxGeneratedVariantsPerBatch} variantes por lote.");
            }
        }

        var combinations = new List<List<(string Name, string Value)>> { new() };
        foreach (var (name, values) in axes)
        {
            var next = new List<List<(string Name, string Value)>>(combinations.Count * values.Count);
            foreach (var prefix in combinations)
            {
                foreach (var value in values)
                {
                    var copy = new List<(string Name, string Value)>(prefix.Count + 1);
                    copy.AddRange(prefix);
                    copy.Add((name, value));
                    next.Add(copy);
                }
            }

            combinations = next;
        }

        return combinations;
    }

    private static Dictionary<string, VariantItemOverrideRequest> IndexOverrides(
        IReadOnlyList<VariantItemOverrideRequest>? overrides,
        string[] expectedNames)
    {
        var map = new Dictionary<string, VariantItemOverrideRequest>(StringComparer.Ordinal);
        if (overrides is not { Count: > 0 })
        {
            return map;
        }

        foreach (var item in overrides)
        {
            if (item?.Attributes is null || item.Attributes.Count != expectedNames.Length)
            {
                throw new DomainException("variant_override_invalid",
                    "Cada personalización de variante debe indicar todos los atributos seleccionados.");
            }

            var pairs = item.Attributes.Select(a => (
                Name: ProductVariantAttribute.NormalizePart(a.Name, ProductVariantAttribute.NameMaxLength, "variant_attribute_name_invalid", "El nombre del atributo"),
                Value: ProductVariantAttribute.NormalizePart(a.Value, ProductVariantAttribute.ValueMaxLength, "variant_attribute_value_invalid", "El valor del atributo")))
                .ToList();
            if (!expectedNames.All(expected => pairs.Any(p => string.Equals(p.Name, expected, StringComparison.OrdinalIgnoreCase))))
            {
                throw new DomainException("variant_override_invalid",
                    "Los atributos de la personalización no coinciden con los ejes seleccionados.");
            }

            var key = BuildCombinationKey(pairs);
            if (!map.TryAdd(key, item))
            {
                throw new DomainException("variant_override_duplicated",
                    "Hay más de una personalización para la misma combinación de atributos.");
            }
        }

        return map;
    }

    private static string BuildCombinationKey(IEnumerable<(string Name, string Value)> attributes) =>
        string.Join('|', attributes
            .OrderBy(a => a.Name.ToUpperInvariant(), StringComparer.Ordinal)
            .Select(a => $"{a.Name.Trim().ToUpperInvariant()}={a.Value.Trim().ToUpperInvariant()}"));

    private static string SlugifyCode(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToUpperInvariant(ch));
            }
            else if (ch is ' ' or '-' or '_' or '.')
            {
                if (sb.Length > 0 && sb[^1] != '-')
                {
                    sb.Append('-');
                }
            }
        }

        var slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "VAR" : slug[..Math.Min(slug.Length, 12)];
    }
}
