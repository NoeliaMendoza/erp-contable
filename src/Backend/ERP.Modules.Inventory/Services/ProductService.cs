using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using ERP.Modules.Inventory.Validators;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

/// <summary>Casos de uso del catálogo de productos, servicios, kits y variantes.</summary>
public sealed partial class ProductService(InventoryDbContext db, ITenantContext tenant, TimeProvider clock)
{
    private const string BarcodeIndex = "ix_products_tenant_id_barcode";

    public Task<PagedResult<ProductResponse>> ListAsync(
        PageRequest page, ProductKind? kind, bool? isActive, Guid? categoryId, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var query = db.Products.AsNoTracking();
            if (kind is not null)
            {
                query = query.Where(p => p.Kind == kind);
            }

            if (isActive is not null)
            {
                query = query.Where(p => p.IsActive == isActive);
            }

            if (categoryId is not null)
            {
                query = query.Where(p => p.CategoryId == categoryId);
            }

            if (page.Term is { } term)
            {
                var pattern = SearchPattern.Contains(term);
                query = query.Where(p =>
                    EF.Functions.ILike(p.Sku, pattern, "\\")
                    || EF.Functions.ILike(p.Name, pattern, "\\")
                    || (p.Barcode != null && EF.Functions.ILike(p.Barcode, pattern, "\\")));
            }

            var total = await query.CountAsync(ct);
            var rows = await query.OrderBy(p => p.Sku).ThenBy(p => p.Id)
                .Skip(page.Skip).Take(page.SafePageSize)
                .Join(db.Units.AsNoTracking(), p => p.UnitId, u => u.Id, (p, u) => new
                {
                    Product = p,
                    UnitCode = u.Code,
                    UnitName = u.Name,
                    CategoryName = db.Categories.Where(c => c.Id == p.CategoryId).Select(c => c.Name).FirstOrDefault(),
                })
                .ToListAsync(ct);

            var productIds = rows.Select(r => r.Product.Id).ToArray();
            var (variantsByProduct, componentsByKit) = await LoadCatalogMetadataAsync(productIds, ct);

            var items = rows.Select(r => new ProductResponse(
                    r.Product.Id,
                    r.Product.Sku,
                    r.Product.Name,
                    r.Product.Kind.ToString(),
                    r.Product.UnitId,
                    r.UnitCode,
                    r.UnitName,
                    r.Product.Price,
                    r.Product.IsActive,
                    r.Product.VatTreatment.ToString(),
                    r.Product.CategoryId,
                    r.CategoryName,
                    r.Product.Barcode,
                    r.Product.Description,
                    r.Product.Cost,
                    r.Product.TracksInventory,
                    r.Product.MinStock,
                    r.Product.TrackingMode.ToString(),
                    r.Product.VariantGroupId,
                    variantsByProduct.GetValueOrDefault(r.Product.Id),
                    r.Product.Kind == ProductKind.Kit ? componentsByKit.GetValueOrDefault(r.Product.Id) ?? [] : null))
                .ToList();
            return new PagedResult<ProductResponse>(items, total, page.SafePage, page.SafePageSize);
        }, cancellationToken);

    public Task<ProductResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var row = await db.Products.AsNoTracking()
                .Where(p => p.Id == id)
                .Join(db.Units.AsNoTracking(), p => p.UnitId, u => u.Id, (p, u) => new
                {
                    Product = p,
                    UnitCode = u.Code,
                    UnitName = u.Name,
                    CategoryName = db.Categories.Where(c => c.Id == p.CategoryId).Select(c => c.Name).FirstOrDefault(),
                })
                .SingleOrDefaultAsync(ct)
                ?? throw new NotFoundException("Artículo", id);

            var (variantsByProduct, componentsByKit) = await LoadCatalogMetadataAsync([id], ct);
            return new ProductResponse(
                row.Product.Id,
                row.Product.Sku,
                row.Product.Name,
                row.Product.Kind.ToString(),
                row.Product.UnitId,
                row.UnitCode,
                row.UnitName,
                row.Product.Price,
                row.Product.IsActive,
                row.Product.VatTreatment.ToString(),
                row.Product.CategoryId,
                row.CategoryName,
                row.Product.Barcode,
                row.Product.Description,
                row.Product.Cost,
                row.Product.TracksInventory,
                row.Product.MinStock,
                row.Product.TrackingMode.ToString(),
                row.Product.VariantGroupId,
                variantsByProduct.GetValueOrDefault(id),
                row.Product.Kind == ProductKind.Kit ? componentsByKit.GetValueOrDefault(id) ?? [] : null);
        }, cancellationToken);

    public Task<ProductResponse> CreateAsync(SaveProductRequest request, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var tenantId = tenant.RequireTenantId();
            var unit = await RequireAssignableUnitAsync(request.UnitId, currentUnitId: null, ct);
            var category = await RequireAssignableCategoryAsync(request.CategoryId, currentCategoryId: null, ct);
            var product = Product.Create(Guid.CreateVersion7(), tenantId, ToData(request), clock.GetUtcNow(), tenant.UserId);
            await EnsureCodesAvailableAsync(product.Sku, product.Barcode, null, ct);

            var kitResponses = await SyncKitComponentsAsync(tenantId, product, request.KitComponents, existingComponentIds: [], isCreate: true, ct);
            db.Products.Add(product);
            await SaveAsync(product, ct);
            return ToResponse(product, unit, category, variantAttributes: null, kitResponses);
        }, cancellationToken);

    public Task<ProductResponse> UpdateAsync(Guid id, SaveProductRequest request, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var tenantId = tenant.RequireTenantId();
            await db.Database.ExecuteSqlAsync(
                $"SELECT id FROM inventory.products WHERE tenant_id = {tenantId} AND id = {id} FOR UPDATE", ct);
            var product = await FindAsync(id, ct);
            var nextKind = ParseKind(request.Kind);
            await ValidateKindTransitionAsync(product, nextKind, request.KitComponents, ct);

            var data = ToData(request) with
            {
                TrackingMode = request.TrackingMode is null
                    ? (nextKind == ProductKind.Product ? product.TrackingMode : InventoryTrackingMode.None)
                    : ParseTrackingMode(request.TrackingMode),
                VariantGroupId = nextKind == ProductKind.Product ? product.VariantGroupId : null,
            };
            if (product.TrackingMode != data.TrackingMode
                && await db.InventoryMovementLines.AsNoTracking().AnyAsync(l => l.ProductId == id, ct))
            {
                throw new ConflictException("product_tracking_mode_locked",
                    "No se puede cambiar el modo de trazabilidad de un artículo que ya registra movimientos.");
            }

            if (nextKind == ProductKind.Product
                && (data.TracksInventory == false || data.TrackingMode == InventoryTrackingMode.Serial)
                && await db.ProductKitComponents.AnyAsync(c => c.ComponentProductId == id, ct))
            {
                throw new ConflictException("kit_component_tracking_locked",
                    "Retire el artículo de sus kits antes de desactivar su inventario o cambiar a control por serie.");
            }

            var unit = await RequireAssignableUnitAsync(request.UnitId, product.UnitId, ct);
            var category = await RequireAssignableCategoryAsync(request.CategoryId, product.CategoryId, ct);
            await EnsureCodesAvailableAsync(Product.NormalizeSku(request.Sku), Product.NormalizeBarcode(request.Barcode), id, ct);

            var existingKitComponents = await db.ProductKitComponents
                .Where(c => c.KitProductId == id)
                .ToListAsync(ct);
            var existingIds = existingKitComponents.Select(c => c.ComponentProductId).ToHashSet();

            product.Update(data, clock.GetUtcNow(), tenant.UserId);
            if (existingKitComponents.Count > 0)
            {
                db.ProductKitComponents.RemoveRange(existingKitComponents);
                await SaveAsync(product, ct);
            }

            var kitResponses = await SyncKitComponentsAsync(tenantId, product, request.KitComponents, existingIds, isCreate: false, ct);
            await SaveAsync(product, ct);

            var (variantsByProduct, _) = await LoadCatalogMetadataAsync([id], ct);
            return ToResponse(product, unit, category, variantsByProduct.GetValueOrDefault(id), kitResponses);
        }, cancellationToken);

    /// <summary>Baja lógica. Reactivar exige que su unidad (y su categoría, si tiene) estén activas.</summary>
    public Task<ProductResponse> SetStatusAsync(Guid id, bool isActive, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var product = await FindAsync(id, ct);
            var unit = await db.Units.SingleAsync(u => u.Id == product.UnitId, ct);
            var category = product.CategoryId is { } categoryId
                ? await db.Categories.SingleAsync(c => c.Id == categoryId, ct)
                : null;

            if (isActive && !unit.IsActive)
            {
                throw new DomainException("unit_inactive",
                    $"No se puede activar: la unidad {unit.Code} está inactiva. Active la unidad o cambie la del artículo.");
            }

            if (isActive && category is { IsActive: false })
            {
                throw new DomainException("category_inactive",
                    $"No se puede activar: la categoría {category.Name} está inactiva. Actívela o cambie la del artículo.");
            }

            product.SetActive(isActive, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(ct);
            var (variantsByProduct, componentsByKit) = await LoadCatalogMetadataAsync([id], ct);
            return ToResponse(
                product,
                unit,
                category,
                variantsByProduct.GetValueOrDefault(id),
                product.Kind == ProductKind.Kit ? componentsByKit.GetValueOrDefault(id) ?? [] : null);
        }, cancellationToken);

    private async Task<Unit> RequireAssignableUnitAsync(Guid unitId, Guid? currentUnitId, CancellationToken ct)
    {
        var unit = await db.Units.SingleOrDefaultAsync(u => u.Id == unitId, ct)
            ?? throw new DomainException("unit_not_available", "La unidad seleccionada no existe en esta empresa.");

        if (!unit.IsActive && unit.Id != currentUnitId)
        {
            throw new DomainException("unit_inactive", $"La unidad {unit.Code} está inactiva. Elija una unidad activa.");
        }

        return unit;
    }

    private async Task<Category?> RequireAssignableCategoryAsync(Guid? categoryId, Guid? currentCategoryId, CancellationToken ct)
    {
        if (categoryId is null || categoryId == Guid.Empty)
        {
            return null;
        }

        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, ct)
            ?? throw new DomainException("category_not_available", "La categoría seleccionada no existe en esta empresa.");

        if (!category.IsActive && category.Id != currentCategoryId)
        {
            throw new DomainException("category_inactive", $"La categoría {category.Name} está inactiva. Elija una categoría activa.");
        }

        return category;
    }

    private async Task<Product> FindAsync(Guid id, CancellationToken ct) =>
        await db.Products.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Artículo", id);

    private async Task EnsureCodesAvailableAsync(string sku, string? barcode, Guid? exceptId, CancellationToken ct)
    {
        if (await db.Products.AnyAsync(p => p.Sku == sku && p.Id != exceptId, ct))
        {
            throw DuplicateSku(sku);
        }

        if (barcode is not null && await db.Products.AnyAsync(p => p.Barcode == barcode && p.Id != exceptId, ct))
        {
            throw DuplicateBarcode(barcode);
        }
    }

    private async Task SaveAsync(Product product, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolation.Is(ex))
        {
            throw UniqueViolation.Constraint(ex) == BarcodeIndex && product.Barcode is not null
                ? DuplicateBarcode(product.Barcode)
                : DuplicateSku(product.Sku);
        }
    }

    private static ProductData ToData(SaveProductRequest r) =>
        new(r.Sku, r.Name, ParseKind(r.Kind), r.UnitId, r.Price, ParseVat(r.VatTreatment),
            r.CategoryId, r.Barcode, r.Description, r.Cost, r.TracksInventory, r.MinStock, ParseTrackingMode(r.TrackingMode));

    private static InventoryTrackingMode ParseTrackingMode(string? value) =>
        TrackingModeParser.TryParse(value, out var parsed)
            ? parsed
            : throw new DomainException("product_tracking_invalid", "El modo de trazabilidad debe ser None, Lot o Serial.");

    private static ProductKind ParseKind(string kind) =>
        KindParser.TryParse(kind, out var parsed)
            ? parsed
            : throw new DomainException("product_kind_invalid", "El tipo debe ser Product (producto), Service (servicio) o Kit (kit comercial).");

    private static VatTreatment ParseVat(string? value) =>
        VatTreatmentParser.TryParse(value, out var parsed)
            ? parsed
            : throw new DomainException("product_vat_invalid", "Seleccione el tratamiento de IVA del artículo.");

    private static ConflictException DuplicateSku(string sku) =>
        new("product_sku_duplicated", $"Ya existe un artículo con el SKU '{sku}' en esta empresa.");

    private static ConflictException DuplicateBarcode(string barcode) =>
        new("product_barcode_duplicated", $"Ya existe un artículo con el código de barras '{barcode}' en esta empresa.");

    private static ProductResponse ToResponse(
        Product p,
        Unit u,
        Category? c,
        IReadOnlyList<ProductVariantAttributeDto>? variantAttributes = null,
        IReadOnlyList<KitComponentResponse>? kitComponents = null) =>
        new(p.Id, p.Sku, p.Name, p.Kind.ToString(), p.UnitId, u.Code, u.Name, p.Price, p.IsActive,
            p.VatTreatment.ToString(), p.CategoryId, c?.Name, p.Barcode, p.Description, p.Cost, p.TracksInventory, p.MinStock,
            p.TrackingMode.ToString(), p.VariantGroupId, variantAttributes, kitComponents);
}
