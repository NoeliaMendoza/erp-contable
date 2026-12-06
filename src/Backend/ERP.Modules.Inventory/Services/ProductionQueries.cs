using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

internal static class ProductionQueries
{
    internal static IQueryable<ProductionProductOption> Products(InventoryDbContext db, IQueryable<Product> products) =>
        from p in products.AsNoTracking()
        join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
        orderby p.Sku
        select new ProductionProductOption(p.Id, p.Sku, p.Name, u.Code);

    internal static async Task EnsureProductsAsync(InventoryDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var keys = ids.Distinct().Order().ToArray();
        var products = await db.Products.FromSqlInterpolated($"SELECT * FROM inventory.products WHERE id = ANY({keys}) ORDER BY id FOR SHARE").AsNoTracking().ToListAsync(ct);
        if (products.Count != keys.Length || products.Any(p => !p.IsActive || !p.TracksInventory || p.Kind != ProductKind.Product))
        { throw new DomainException("production_product_not_available", "Use productos activos con inventario de esta empresa; no se producen servicios."); }
    }

    internal static async Task EnsureWarehouseAsync(InventoryDbContext db, Guid id, CancellationToken ct)
    {
        var warehouse = await db.Warehouses.FromSqlInterpolated($"SELECT * FROM inventory.warehouses WHERE id = {id} FOR SHARE").AsNoTracking().SingleOrDefaultAsync(ct);
        if (warehouse is null || !warehouse.IsActive) { throw new DomainException("production_warehouse_not_available", "Use una bodega activa de esta empresa."); }
    }

    internal static string Pattern(string term) => "%" + term.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
