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

/// <summary>Consultas de pantalla: existencias por bodega, kardex y trazabilidad por lote/serie. Solo lectura.</summary>
public sealed class StockReportService(InventoryDbContext db, ITenantContext tenant, TimeProvider clock)
{
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    /// <summary>Artículos que controlan inventario con su existencia en la bodega (0 si nunca tuvieron movimientos).</summary>
    public Task<StockReportResponse> GetStockAsync(Guid? warehouseId, PageRequest page, bool? isActive, bool? belowMinimum, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var warehouse = await ResolveWarehouseAsync(warehouseId, ct);
            var products = db.Products.AsNoTracking().Where(p => p.TracksInventory);
            if (isActive is not null)
            {
                products = products.Where(p => p.IsActive == isActive);
            }

            if (page.Term is { } term)
            {
                var pattern = SearchPattern.Contains(term);
                products = products.Where(p => EF.Functions.ILike(p.Sku, pattern, "\\")
                    || (p.Barcode != null && EF.Functions.ILike(p.Barcode, pattern, "\\"))
                    || EF.Functions.ILike(p.Name, pattern, "\\"));
            }

            var query =
                from p in products
                join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
                join s in db.StockBalances.AsNoTracking().Where(s => s.WarehouseId == warehouse.Id) on p.Id equals s.ProductId into balances
                from s in balances.DefaultIfEmpty()
                select new
                {
                    p.Id,
                    p.Sku,
                    p.Name,
                    p.Barcode,
                    p.TrackingMode,
                    UnitCode = u.Code,
                    p.IsActive,
                    p.MinStock,
                    OnHand = s == null ? 0m : s.QuantityOnHand,
                    Reserved = s == null ? 0m : s.QuantityReserved,
                    Average = s == null ? 0m : s.AverageCost,
                };

            if (belowMinimum == true)
            {
                query = query.Where(row => row.MinStock.HasValue && row.OnHand < row.MinStock.Value);
            }

            var total = await query.CountAsync(ct);
            var totalValue = await query.SumAsync(r => Math.Floor(r.OnHand * r.Average * 100m + 0.5m) / 100m, ct);
            var rows = await query.OrderBy(r => r.Sku).ThenBy(r => r.Id)
                .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(ct);
            var items = rows.Select(r => new StockItemResponse(
                    r.Id, r.Sku, r.Name, r.UnitCode, r.IsActive, r.OnHand, r.Reserved, r.OnHand - r.Reserved, r.Average,
                    StockBalance.RoundAmount(r.OnHand * r.Average), r.MinStock, r.MinStock is { } min && r.OnHand < min,
                    r.Barcode, r.TrackingMode.ToString()))
                .ToList();

            return new StockReportResponse(WarehouseService.ToResponse(warehouse),
                new PagedResult<StockItemResponse>(items, total, page.SafePage, page.SafePageSize), totalValue);
        }, cancellationToken);

    /// <summary>Kardex del artículo en la bodega, en el orden en que se registraron los movimientos, con detalle de lotes y series.</summary>
    public Task<KardexResponse> GetKardexAsync(Guid productId, Guid? warehouseId, DateOnly? from, DateOnly? to, PageRequest page,
        Guid? movementId, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var product = await (
                    from p in db.Products.AsNoTracking()
                    join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
                    where p.Id == productId
                    select new { p.Id, p.Sku, p.Name, UnitCode = u.Code })
                .SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Artículo", productId);
            var warehouse = await ResolveWarehouseAsync(warehouseId, ct);
            var balance = await db.StockBalances.AsNoTracking()
                .SingleOrDefaultAsync(s => s.ProductId == productId && s.WarehouseId == warehouse.Id, ct);

            var query =
                from l in db.InventoryMovementLines.AsNoTracking()
                join m in db.InventoryMovements.AsNoTracking() on l.MovementId equals m.Id
                where l.ProductId == productId && m.WarehouseId == warehouse.Id
                select new { Line = l, Movement = m };
            if (from is not null)
            {
                query = query.Where(x => x.Movement.MovementDate >= from);
            }

            if (to is not null)
            {
                query = query.Where(x => x.Movement.MovementDate <= to);
            }

            if (movementId is { } id)
            {
                var sequence = await query.Where(x => x.Movement.Id == id)
                    .Select(x => (long?)x.Line.Sequence).SingleOrDefaultAsync(ct)
                    ?? throw new NotFoundException("Movimiento de kardex", id);
                var preceding = await query.CountAsync(x => x.Line.Sequence < sequence, ct);
                page = page with { Page = preceding / page.SafePageSize + 1 };
            }

            var total = await query.CountAsync(ct);
            var rows = await query.OrderBy(x => x.Line.Sequence).ThenBy(x => x.Movement.CreatedAtUtc).ThenBy(x => x.Line.Id)
                .Skip(page.Skip).Take(page.SafePageSize).ToListAsync(ct);

            var lineIds = rows.Select(r => r.Line.Id).ToArray();
            var lotDetails = lineIds.Length == 0
                ? []
                : await db.InventoryMovementLineLots.AsNoTracking()
                    .Where(d => lineIds.Contains(d.MovementLineId))
                    .OrderBy(d => d.ExpirationDate)
                    .ThenBy(d => d.LotCode)
                    .ToListAsync(ct);
            var serialDetails = lineIds.Length == 0
                ? []
                : await db.InventoryMovementLineSerials.AsNoTracking()
                    .Where(d => lineIds.Contains(d.MovementLineId))
                    .OrderBy(d => d.SerialNumber)
                    .ToListAsync(ct);

            var lotsByLine = lotDetails.GroupBy(d => d.MovementLineId)
                .ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyList<KardexLotEntryResponse>)g
                        .Select(d => new KardexLotEntryResponse(d.LotCode, d.ExpirationDate, d.Quantity, d.ReceiptUnitCost))
                        .ToList());
            var serialsByLine = serialDetails.GroupBy(d => d.MovementLineId)
                .ToDictionary(
                    g => g.Key,
                    g => (IReadOnlyList<KardexSerialEntryResponse>)g
                        .Select(d => new KardexSerialEntryResponse(d.SerialNumber, d.ReceiptUnitCost))
                        .ToList());

            var entries = rows.Select(x => new KardexEntryResponse(
                    x.Movement.Id,
                    x.Line.Sequence,
                    x.Movement.MovementDate,
                    x.Movement.CreatedAtUtc,
                    x.Movement.Kind.ToString(),
                    x.Movement.SourceModule,
                    x.Movement.SourceDocumentType,
                    x.Movement.SourceDocumentId,
                    x.Movement.Kind == InventoryMovementKind.Entrada ? x.Line.Quantity : 0m,
                    x.Movement.Kind == InventoryMovementKind.Salida ? x.Line.Quantity : 0m,
                    x.Line.UnitCost,
                    x.Line.LineCost,
                    x.Line.QuantityAfter,
                    x.Line.AverageCostAfter,
                    lotsByLine.GetValueOrDefault(x.Line.Id) ?? [],
                    serialsByLine.GetValueOrDefault(x.Line.Id) ?? []))
                .ToList();

            return new KardexResponse(product.Id, product.Sku, product.Name, product.UnitCode, WarehouseService.ToResponse(warehouse),
                balance?.QuantityOnHand ?? 0m, balance?.AverageCost ?? 0m,
                new PagedResult<KardexEntryResponse>(entries, total, page.SafePage, page.SafePageSize));
        }, cancellationToken);

    /// <summary>Saldos por lote de un artículo en una bodega, proponiendo primero los vigentes por FEFO.</summary>
    public Task<ProductLotsResponse> GetLotsAsync(
        Guid productId,
        Guid? warehouseId,
        bool onlyAvailable,
        DateOnly? asOf,
        CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var product = await RequireProductSummaryAsync(productId, ct);
            var warehouse = await ResolveWarehouseAsync(warehouseId, ct);
            var referenceDate = asOf ?? TodayInEcuador();
            var balance = await db.StockBalances.AsNoTracking()
                .SingleOrDefaultAsync(s => s.ProductId == productId && s.WarehouseId == warehouse.Id, ct);
            var averageCost = balance?.AverageCost ?? 0m;

            var query = db.StockLotBalances.AsNoTracking()
                .Where(l => l.ProductId == productId && l.WarehouseId == warehouse.Id);
            if (onlyAvailable)
            {
                query = query.Where(l => l.QuantityOnHand > 0m && l.ExpirationDate >= referenceDate);
            }

            var rows = await query
                .OrderBy(l => l.ExpirationDate < referenceDate)
                .ThenBy(l => l.ExpirationDate)
                .ThenBy(l => l.LotCode)
                .ToListAsync(ct);

            var lots = rows.Select(l => new StockLotResponse(
                    l.Id,
                    l.WarehouseId,
                    l.ProductId,
                    l.LotCode,
                    l.ExpirationDate,
                    l.QuantityOnHand,
                    l.ExpirationDate < referenceDate,
                    l.ReceiptUnitCost,
                    averageCost,
                    StockBalance.RoundAmount(l.QuantityOnHand * averageCost)))
                .ToList();

            return new ProductLotsResponse(
                product.Id,
                product.Sku,
                product.Name,
                product.UnitCode,
                product.TrackingMode.ToString(),
                WarehouseService.ToResponse(warehouse),
                referenceDate,
                averageCost,
                lots);
        }, cancellationToken);

    /// <summary>Propuesta de despacho FEFO para una cantidad solicitada, bloqueando lotes vencidos.</summary>
    public Task<FefoProposalResponse> ProposeFefoAsync(
        Guid productId,
        Guid? warehouseId,
        decimal quantity,
        DateOnly? date,
        CancellationToken cancellationToken)
    {
        if (!StockBalance.IsValidQuantity(quantity))
        {
            throw new DomainException("inventory_quantity_invalid",
                "Indique una cantidad mayor que cero con hasta cuatro decimales.");
        }

        return db.InTenantTransactionAsync(async ct =>
        {
            var product = await RequireProductSummaryAsync(productId, ct);
            if (product.TrackingMode != InventoryTrackingMode.Lot)
            {
                throw new DomainException("inventory_lot_not_enabled",
                    "La sugerencia FEFO solo aplica a artículos con control por lote.");
            }

            var warehouse = await ResolveWarehouseAsync(warehouseId, ct);
            var referenceDate = date ?? TodayInEcuador();
            var balance = await db.StockBalances.AsNoTracking()
                .SingleOrDefaultAsync(s => s.ProductId == productId && s.WarehouseId == warehouse.Id, ct);
            var averageCost = balance?.AverageCost ?? 0m;

            var validLots = await db.StockLotBalances.AsNoTracking()
                .Where(l => l.ProductId == productId
                    && l.WarehouseId == warehouse.Id
                    && l.QuantityOnHand > 0m
                    && l.ExpirationDate >= referenceDate)
                .OrderBy(l => l.ExpirationDate)
                .ThenBy(l => l.LotCode)
                .ToListAsync(ct);

            var allocations = new List<FefoLotProposalItemResponse>();
            var remaining = quantity;
            foreach (var lot in validLots)
            {
                if (remaining <= 0m)
                {
                    break;
                }

                var allocated = Math.Min(remaining, lot.QuantityOnHand);
                allocations.Add(new FefoLotProposalItemResponse(
                    lot.Id,
                    lot.LotCode,
                    lot.ExpirationDate,
                    lot.QuantityOnHand,
                    allocated,
                    lot.ReceiptUnitCost,
                    averageCost));
                remaining -= allocated;
            }

            return new FefoProposalResponse(
                productId,
                warehouse.Id,
                referenceDate,
                quantity,
                quantity - remaining,
                averageCost,
                allocations);
        }, cancellationToken);
    }

    /// <summary>Listado de series registradas para un artículo, opcionalmente filtradas por bodega y estado.</summary>
    public Task<ProductSerialsResponse> GetSerialsAsync(
        Guid productId,
        Guid? warehouseId,
        string? status,
        CancellationToken cancellationToken)
    {
        ProductSerialStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (int.TryParse(status, out _)
                || !Enum.TryParse<ProductSerialStatus>(status.Trim(), ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                throw new DomainException("inventory_serial_status_invalid",
                    "El filtro de estado debe ser Available, Sold o ReturnedToSupplier.");
            }

            parsedStatus = parsed;
        }

        return db.InTenantTransactionAsync(async ct =>
        {
            var product = await RequireProductSummaryAsync(productId, ct);
            var warehouse = warehouseId is { } wid
                ? await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == wid, ct)
                    ?? throw new NotFoundException("Bodega", wid)
                : null;

            var query =
                from s in db.ProductSerials.AsNoTracking()
                join w in db.Warehouses.AsNoTracking() on s.WarehouseId equals w.Id
                join b in db.StockBalances.AsNoTracking()
                    on new { s.ProductId, s.WarehouseId } equals new { b.ProductId, b.WarehouseId } into balances
                from b in balances.DefaultIfEmpty()
                where s.ProductId == productId
                select new
                {
                    Serial = s,
                    WarehouseCode = w.Code,
                    WarehouseName = w.Name,
                    AverageCost = b == null ? 0m : b.AverageCost,
                };

            if (warehouse is not null)
            {
                query = query.Where(x => x.Serial.WarehouseId == warehouse.Id);
            }

            if (parsedStatus is { } filterStatus)
            {
                query = query.Where(x => x.Serial.Status == filterStatus);
            }

            var rows = await query
                .OrderBy(x => x.Serial.Status)
                .ThenBy(x => x.Serial.SerialNumber)
                .ToListAsync(ct);

            var serials = rows.Select(x => new ProductSerialResponse(
                    x.Serial.Id,
                    x.Serial.ProductId,
                    x.Serial.WarehouseId,
                    x.WarehouseCode,
                    x.WarehouseName,
                    x.Serial.SerialNumber,
                    x.Serial.Status.ToString(),
                    x.Serial.ReceiptUnitCost,
                    x.AverageCost))
                .ToList();

            return new ProductSerialsResponse(
                product.Id,
                product.Sku,
                product.Name,
                product.UnitCode,
                product.TrackingMode.ToString(),
                warehouse is null ? null : WarehouseService.ToResponse(warehouse),
                serials);
        }, cancellationToken);
    }

    private async Task<(Guid Id, string Sku, string Name, string UnitCode, InventoryTrackingMode TrackingMode)> RequireProductSummaryAsync(
        Guid productId,
        CancellationToken ct)
    {
        var row = await (
                from p in db.Products.AsNoTracking()
                join u in db.Units.AsNoTracking() on p.UnitId equals u.Id
                where p.Id == productId
                select new { p.Id, p.Sku, p.Name, UnitCode = u.Code, p.TrackingMode })
            .SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Artículo", productId);
        return (row.Id, row.Sku, row.Name, row.UnitCode, row.TrackingMode);
    }

    private DateOnly TodayInEcuador() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), EcuadorTimeZone).DateTime);

    private async Task<Warehouse> ResolveWarehouseAsync(Guid? warehouseId, CancellationToken ct) =>
        warehouseId is { } id
            ? await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, ct) ?? throw new NotFoundException("Bodega", id)
            : await InventoryStockService.EnsureDefaultWarehouseAsync(db, tenant, clock, ct);
}
