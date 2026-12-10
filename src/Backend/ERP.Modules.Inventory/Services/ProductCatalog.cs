using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

/// <summary>
/// Implementación del contrato <see cref="IProductCatalog"/> para otros módulos (p. ej. Ventas y Compras):
/// devuelve solo artículos de la empresa activa, incluyendo componentes de kits cuando correspondan.
/// </summary>
internal sealed class ProductCatalog(InventoryDbContext db, SharedTenantTransactionContext sharedTransaction) : IProductCatalog
{
    public Task<IReadOnlyList<ProductSummary>> GetByIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<ProductSummary>>(sharedTransaction, async ct =>
        {
            if (productIds.Count == 0)
            {
                return [];
            }

            var ids = productIds.Distinct().ToArray();
            var rows = await db.Products.AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .Join(db.Units.AsNoTracking(), p => p.UnitId, u => u.Id, (p, u) => new
                {
                    Product = p,
                    UnitCode = u.Code,
                })
                .ToListAsync(ct);

            var kitIds = rows.Where(r => r.Product.Kind == ProductKind.Kit).Select(r => r.Product.Id).ToArray();
            Dictionary<Guid, IReadOnlyList<KitComponentSummary>> componentsByKit = [];
            if (kitIds.Length > 0)
            {
                var componentRows = await (
                        from c in db.ProductKitComponents.AsNoTracking()
                        join cp in db.Products.AsNoTracking() on c.ComponentProductId equals cp.Id
                        join cu in db.Units.AsNoTracking() on cp.UnitId equals cu.Id
                        where kitIds.Contains(c.KitProductId)
                        orderby cp.Sku
                        select new
                        {
                            c.KitProductId,
                            Summary = new KitComponentSummary(
                                cp.Id,
                                cp.Sku,
                                cp.Name,
                                cu.Code,
                                cp.IsActive,
                                cp.TracksInventory,
                                c.Quantity,
                                cp.TrackingMode),
                        })
                    .ToListAsync(ct);

                componentsByKit = componentRows
                    .GroupBy(x => x.KitProductId)
                    .ToDictionary(g => g.Key, g => (IReadOnlyList<KitComponentSummary>)g.Select(x => x.Summary).ToList());
            }

            return rows.Select(r => new ProductSummary(
                    r.Product.Id,
                    r.Product.Sku,
                    r.Product.Name,
                    r.Product.Kind == ProductKind.Service,
                    r.UnitCode,
                    r.Product.IsActive,
                    r.Product.VatTreatment,
                    r.Product.TracksInventory,
                    r.Product.Barcode,
                    r.Product.Price,
                    r.Product.Cost,
                    r.Product.TrackingMode,
                    r.Product.Kind == ProductKind.Kit,
                    r.Product.Kind == ProductKind.Kit
                        ? componentsByKit.GetValueOrDefault(r.Product.Id) ?? []
                        : null))
                .ToList();
        }, cancellationToken);
}
