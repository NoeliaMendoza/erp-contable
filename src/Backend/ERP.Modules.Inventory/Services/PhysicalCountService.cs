using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

public sealed class PhysicalCountService(
    InventoryDbContext db,
    ITenantContext tenant,
    TimeProvider clock,
    SharedTenantTransactionContext transaction,
    InventoryStockService stock,
    StockAdjustmentService adjustments)
{
    private sealed record CountProductSummary(string Sku, string Name, string UnitCode);

    public Task<PagedResult<PhysicalCountResponse>> ListAsync(
        Guid? warehouseId,
        Guid? productId,
        bool? pending,
        PageRequest page,
        CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var warehouse = warehouseId is { } wid
                ? await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == wid, token)
                    ?? throw new NotFoundException("Bodega", wid)
                : await InventoryStockService.EnsureDefaultWarehouseAsync(db, tenant, clock, token);

            if (productId is { } pid && !await db.Products.AsNoTracking().AnyAsync(p => p.Id == pid, token))
            {
                throw new NotFoundException("Artículo", pid);
            }

            var counts = db.PhysicalCounts.AsNoTracking().Where(c => c.WarehouseId == warehouse.Id);
            if (productId is { } targetProductId)
            {
                counts = counts.Where(c => c.ProductId == targetProductId);
            }

            if (pending is not null)
            {
                counts = pending.Value
                    ? counts.Where(c => c.AppliedAt == null)
                    : counts.Where(c => c.AppliedAt != null);
            }

            var total = await counts.CountAsync(token);
            var items = await Project(counts
                    .OrderByDescending(c => c.CreatedAt)
                    .ThenByDescending(c => c.Id)
                    .Skip(page.Skip)
                    .Take(page.SafePageSize))
                .ToListAsync(token);
            return new PagedResult<PhysicalCountResponse>(items, total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<PhysicalCountResponse> GetAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
            await Project(db.PhysicalCounts.AsNoTracking().Where(c => c.Id == id)).SingleOrDefaultAsync(token)
                ?? throw new NotFoundException("Conteo físico", id),
            ct);

    public Task<PhysicalCountResponse> RegisterAsync(RegisterPhysicalCountRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CountId == Guid.Empty || !PhysicalCount.IsValidCounted(request.Counted))
        {
            throw new DomainException("physical_count_invalid",
                "Indique un identificador y una cantidad no negativa con hasta cuatro decimales.");
        }

        return db.InTenantTransactionAsync(async token =>
        {
            var tenantId = tenant.RequireTenantId();
            await LockCountAsync(tenantId, request.CountId, token);

            var previous = await db.PhysicalCounts.AsNoTracking()
                .SingleOrDefaultAsync(c => c.Id == request.CountId, token);
            if (previous is not null)
            {
                if (previous.ProductId != request.ProductId
                    || previous.WarehouseId != request.WarehouseId
                    || previous.Counted != request.Counted)
                {
                    throw new ConflictException("physical_count_id_conflict", "El identificador ya corresponde a otro conteo.");
                }

                var existingProduct = await LoadProductSummaryAsync(previous.ProductId, token);
                return ToResponse(previous, existingProduct);
            }

            var product = await EnsureCountableAsync(request.WarehouseId, request.ProductId, token);
            var balance = await db.StockBalances
                .FromSql($"""
                    SELECT * FROM inventory.stock_balances
                    WHERE tenant_id = {tenantId} AND warehouse_id = {request.WarehouseId} AND product_id = {request.ProductId}
                    FOR SHARE
                    """)
                .AsNoTracking()
                .SingleOrDefaultAsync(token);

            var count = PhysicalCount.Create(
                request.CountId,
                tenantId,
                request.WarehouseId,
                request.ProductId,
                request.Counted,
                balance?.QuantityOnHand ?? 0m,
                balance?.AverageCost ?? 0m,
                balance?.LastSequence ?? 0,
                clock.GetUtcNow(),
                tenant.UserId);
            db.PhysicalCounts.Add(count);
            await db.SaveChangesAsync(token);
            return ToResponse(count, product);
        }, ct);
    }

    public Task<PhysicalCountResponse> ApplyAsync(Guid id, ApplyPhysicalCountRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        return db.InSharedTenantTransactionAsync(transaction, async token =>
        {
            var tenantId = tenant.RequireTenantId();
            await LockCountAsync(tenantId, id, token);

            var count = await db.PhysicalCounts.SingleOrDefaultAsync(c => c.Id == id, token)
                ?? throw new NotFoundException("Conteo físico", id);
            if (count.AppliedAt is not null)
            {
                var appliedProduct = await LoadProductSummaryAsync(count.ProductId, token);
                return ToResponse(count, appliedProduct);
            }

            var product = await EnsureCountableAsync(count.WarehouseId, count.ProductId, token);
            await stock.EnsureBalanceAsync(count.TenantId, count.ProductId, count.WarehouseId, token);
            var lockedBalance = (await db.StockBalances
                .FromSql($"""
                    SELECT * FROM inventory.stock_balances
                    WHERE tenant_id = {count.TenantId} AND warehouse_id = {count.WarehouseId} AND product_id = {count.ProductId}
                    FOR UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(token)).Single();

            if (lockedBalance.LastSequence != count.BalanceSequence)
            {
                throw new ConflictException("physical_count_stale",
                    "Hubo movimientos después del registro. Realice un nuevo conteo.");
            }

            var nowUtc = clock.GetUtcNow();
            if (count.Difference != 0m)
            {
                var date = request.Date
                    ?? throw new DomainException("physical_count_date_required", "Indique la fecha contable del ajuste.");
                var adjustmentId = Guid.CreateVersion7();
                var increase = count.Difference > 0m;
                var unitCost = increase ? request.UnitCost ?? count.UnitCost : request.UnitCost;
                var result = await adjustments.RegisterAsync(
                    new StockAdjustmentRequest(
                        adjustmentId,
                        count.WarehouseId,
                        count.ProductId,
                        increase ? InventoryMovementKind.Entrada : InventoryMovementKind.Salida,
                        date,
                        Math.Abs(count.Difference),
                        unitCost,
                        $"Diferencia de conteo físico {count.Id:D}",
                        request.OffsetAccountCode),
                    token);
                var appliedUnitCost = increase ? unitCost!.Value : lockedBalance.AverageCost;
                count.ApplyWithAdjustment(
                    adjustmentId,
                    result.MovementId,
                    result.JournalEntryId,
                    appliedUnitCost,
                    result.TotalCost,
                    nowUtc,
                    tenant.UserId);
            }
            else
            {
                if (request.UnitCost is not null)
                {
                    throw new DomainException("inventory_unit_cost_not_allowed",
                        "Un conteo sin diferencias no admite costo unitario de ajuste.");
                }

                count.ApplyWithoutDifference(nowUtc, tenant.UserId);
            }

            await db.SaveChangesAsync(token);
            return ToResponse(count, product);
        }, ct);
    }

    private Task<int> LockCountAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({tenantId.ToString("D") + "|physical-count|" + id.ToString("D")}, 0))",
            ct);

    private async Task<CountProductSummary> EnsureCountableAsync(Guid warehouseId, Guid productId, CancellationToken ct)
    {
        if (warehouseId == Guid.Empty || !await db.Warehouses.AsNoTracking().AnyAsync(w => w.Id == warehouseId && w.IsActive, ct))
        {
            throw new DomainException("inventory_warehouse_not_available",
                "La bodega no existe, no está activa o es de otra empresa.");
        }

        var product = await (
                from p in db.Products.AsNoTracking()
                join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
                where p.Id == productId
                select new { p.Sku, p.Name, UnitCode = u.Code, p.IsActive, p.Kind, p.TracksInventory })
            .SingleOrDefaultAsync(ct)
            ?? throw new DomainException("inventory_product_not_available", $"El artículo {productId} no existe en esta empresa.");

        if (!product.IsActive)
        {
            throw new DomainException("inventory_product_inactive", $"El artículo {productId} está inactivo.");
        }

        if (product.Kind != ProductKind.Product || !product.TracksInventory)
        {
            throw new DomainException("inventory_product_not_tracked",
                $"El artículo {productId} no controla inventario.");
        }

        return new CountProductSummary(product.Sku, product.Name, product.UnitCode);
    }

    private async Task<CountProductSummary> LoadProductSummaryAsync(Guid productId, CancellationToken ct) =>
        await (
            from p in db.Products.AsNoTracking()
            join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
            where p.Id == productId
            select new CountProductSummary(p.Sku, p.Name, u.Code))
        .SingleAsync(ct);

    private IQueryable<PhysicalCountResponse> Project(IQueryable<PhysicalCount> counts) =>
        from c in counts
        join p in db.Products.AsNoTracking() on c.ProductId equals p.Id
        join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
        select new PhysicalCountResponse(
            c.Id,
            c.WarehouseId,
            c.ProductId,
            p.Sku,
            p.Name,
            u.Code,
            c.Recorded,
            c.Counted,
            c.Counted - c.Recorded,
            c.UnitCost,
            c.AdjustmentCost,
            c.CreatedAt,
            c.CreatedBy,
            c.AppliedAt,
            c.AppliedBy,
            c.AdjustmentId,
            c.MovementId,
            c.JournalEntryId,
            c.AppliedUnitCost);

    private static PhysicalCountResponse ToResponse(PhysicalCount c, CountProductSummary p) =>
        new(
            c.Id,
            c.WarehouseId,
            c.ProductId,
            p.Sku,
            p.Name,
            p.UnitCode,
            c.Recorded,
            c.Counted,
            c.Difference,
            c.UnitCost,
            c.AdjustmentCost,
            c.CreatedAt,
            c.CreatedBy,
            c.AppliedAt,
            c.AppliedBy,
            c.AdjustmentId,
            c.MovementId,
            c.JournalEntryId,
            c.AppliedUnitCost);
}
