using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

/// <summary>
/// Asistente anti-pérdidas: lotes por vencer que no alcanzan a venderse, mercadería quieta, fechas comerciales
/// y ofertas temporales. Las reglas viven en <see cref="LossPreventionRules"/>; aquí solo se leen los datos.
/// </summary>
public sealed class LossPreventionService(
    InventoryDbContext db,
    ITenantContext tenant,
    TimeProvider clock,
    SharedTenantTransactionContext sharedTransaction) : ILossPreventionAdvisor
{
    private const string SalesModule = "sales";
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    public Task<LossPreventionReport> GetReportAsync(CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var today = Today();
            var products = await db.Products.AsNoTracking()
                .Where(p => p.IsActive && p.TracksInventory)
                .Select(p => new ProductRow(p.Id, p.Sku, p.Name, p.Price, p.Cost))
                .ToDictionaryAsync(p => p.Id, ct);
            var stock = await StockByProductAsync(ct);
            var sales = await SalesByProductAsync(today.AddDays(-LossPreventionRules.SalesWindowDays), ct);
            var lastSales = await LastSaleByProductAsync(ct);
            var promotions = await ActivePromotionIdsAsync(today, ct);

            var expiring = await ExpiringLotsAsync(today, products, stock, sales, promotions, ct);
            var idle = await IdleStockAsync(today, products, stock, sales, lastSales, promotions, ct);
            var dates = CommercialDates(today, products, stock, sales);

            var summary = new LossPreventionSummary(
                today,
                Round2(expiring.Where(l => l.DaysToExpire >= 0).Sum(l => l.ValueAtRisk)),
                Round2(expiring.Where(l => l.DaysToExpire < 0).Sum(l => l.ValueAtRisk)),
                Round2(idle.Sum(i => i.Value)),
                Round2(expiring.Sum(l => l.RecoverableAmount)),
                expiring.Count(l => l.QuantityAtRisk > 0m),
                promotions.Count);
            return new LossPreventionReport(summary, expiring, idle, dates);
        }, cancellationToken);

    public Task<IReadOnlyList<ProductLookup>> FindProductsAsync(string term, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<ProductLookup>>(sharedTransaction, async ct =>
        {
            var clean = (term ?? string.Empty).Trim();
            if (clean.Length == 0)
            {
                return [];
            }

            var pattern = SearchPattern.Contains(clean);
            return await db.Products.AsNoTracking()
                .Where(p => p.IsActive && (EF.Functions.ILike(p.Name, pattern, "\\") || EF.Functions.ILike(p.Sku, pattern, "\\")))
                .OrderBy(p => p.Name)
                .Take(10)
                .Select(p => new ProductLookup(p.Id, p.Sku, p.Name, p.Price, p.TracksInventory))
                .ToListAsync(ct);
        }, cancellationToken);

    public Task<ProductSalesInsight> GetProductSalesAsync(Guid productId, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var today = Today();
            var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId, ct)
                ?? throw new NotFoundException("Artículo", productId);
            var balances = await db.StockBalances.AsNoTracking().Where(b => b.ProductId == productId).ToListAsync(ct);
            var onHand = balances.Sum(b => b.QuantityOnHand);
            var unitCost = WeightedCost(balances.Select(b => (b.QuantityOnHand, b.AverageCost)), product.Cost);

            var since60 = today.AddDays(-60);
            var since30 = today.AddDays(-30);
            var lines = await SaleLines(since60).Where(x => x.ProductId == productId)
                .Select(x => new { x.Quantity, x.Date }).ToListAsync(ct);
            var sold60 = lines.Sum(l => l.Quantity);
            var sold30 = lines.Where(l => l.Date >= since30).Sum(l => l.Quantity);
            var daily = Round4(sold60 / LossPreventionRules.SalesWindowDays);
            var lastSale = await SaleLines(null).Where(x => x.ProductId == productId)
                .Select(x => (DateOnly?)x.Date).MaxAsync(ct);

            var warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct);
            var lots = await db.StockLotBalances.AsNoTracking()
                .Where(l => l.ProductId == productId && l.QuantityOnHand > 0m)
                .OrderBy(l => l.ExpirationDate)
                .ToListAsync(ct);
            var promos = await PromotionsQuery(true).Where(p => p.ProductId == productId).ToListAsync(ct);

            return new ProductSalesInsight(
                product.Id, product.Sku, product.Name, product.Price, unitCost, onHand,
                sold30, sold60, daily,
                daily > 0m ? decimal.Round(onHand / daily, 1) : null,
                lastSale,
                ProductPromotion.MaxDiscountWithoutLoss(product.Price, unitCost),
                lots.Select(l => new ProductLotSnapshot(
                    l.LotCode, warehouses.GetValueOrDefault(l.WarehouseId, "Bodega"), l.ExpirationDate,
                    l.ExpirationDate.DayNumber - today.DayNumber, l.QuantityOnHand)).ToList(),
                promos.Select(p => ToSummary(p, product.Sku, product.Name, today)).ToList());
        }, cancellationToken);

    public Task<PromotionPreview> PreviewPromotionAsync(CreatePromotionRequest request, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.ProductId, ct)
                ?? throw new NotFoundException("Artículo", request.ProductId);
            var unitCost = await UnitCostAsync(product, ct);
            var today = Today();
            var from = request.ValidFrom ?? today;
            try
            {
                var promo = ProductPromotion.Create(tenant.RequireTenantId(), product, request.DiscountPercent, unitCost,
                    from, request.ValidTo, request.Name, request.Reason, request.LotId, clock.GetUtcNow(), tenant.UserId);
                if (from < today)
                {
                    throw new DomainException("promotion_starts_in_past", "La oferta no puede empezar antes de hoy.");
                }

                return new PromotionPreview(product.Id, product.Sku, product.Name, promo.Name, promo.Reason, product.Price,
                    promo.DiscountPercent, promo.UnitPrice, unitCost, Round4(promo.UnitPrice - unitCost),
                    promo.ValidFrom, promo.ValidTo, request.LotId, true, null);
            }
            catch (DomainException ex)
            {
                var offer = product.Price > 0m ? ProductPromotion.OfferPrice(product.Price, request.DiscountPercent) : 0m;
                return new PromotionPreview(product.Id, product.Sku, product.Name, request.Name ?? $"Oferta {product.Name}",
                    request.Reason ?? string.Empty, product.Price, request.DiscountPercent, offer, unitCost,
                    Round4(offer - unitCost), from, request.ValidTo, request.LotId, false, ex.Message);
            }
        }, cancellationToken);

    public Task<IReadOnlyList<PromotionSummary>> ListPromotionsAsync(bool activeOnly, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<PromotionSummary>>(sharedTransaction, async ct =>
        {
            var today = Today();
            var promos = await PromotionsQuery(activeOnly).OrderByDescending(p => p.CreatedAtUtc).Take(200).ToListAsync(ct);
            var ids = promos.Select(p => p.ProductId).Distinct().ToArray();
            var names = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => (p.Sku, p.Name), ct);
            return promos.Select(p =>
            {
                var (sku, name) = names.GetValueOrDefault(p.ProductId, ("", "Artículo"));
                return ToSummary(p, sku, name, today);
            }).ToList();
        }, cancellationToken);

    /// <summary>Crea la oferta. Solo la llama el usuario desde la pantalla o al confirmar la propuesta del bot.</summary>
    public Task<PromotionSummary> CreatePromotionAsync(CreatePromotionRequest request, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var product = await db.Products.SingleOrDefaultAsync(p => p.Id == request.ProductId, ct)
                ?? throw new NotFoundException("Artículo", request.ProductId);
            var today = Today();
            var from = request.ValidFrom ?? today;
            if (from < today)
            {
                throw new DomainException("promotion_starts_in_past", "La oferta no puede empezar antes de hoy.");
            }

            if (request.LotId is { } lotId && !await db.StockLotBalances.AnyAsync(l => l.Id == lotId && l.ProductId == product.Id, ct))
            {
                throw new DomainException("promotion_lot_invalid", "El lote indicado no pertenece a este artículo.");
            }

            var overlapping = await db.ProductPromotions.AnyAsync(p => p.ProductId == product.Id && p.IsActive
                && p.ValidFrom <= request.ValidTo && p.ValidTo >= from, ct);
            if (overlapping)
            {
                throw new ConflictException("promotion_overlaps",
                    $"'{product.Name}' ya tiene una oferta vigente en esas fechas. Termínela antes de crear otra.");
            }

            var unitCost = await UnitCostAsync(product, ct);
            var promo = ProductPromotion.Create(tenant.RequireTenantId(), product, request.DiscountPercent, unitCost,
                from, request.ValidTo, request.Name, request.Reason, request.LotId, clock.GetUtcNow(), tenant.UserId);
            db.ProductPromotions.Add(promo);
            await db.SaveChangesAsync(ct);
            return ToSummary(promo, product.Sku, product.Name, today);
        }, cancellationToken);

    public Task<PromotionSummary> CancelPromotionAsync(Guid id, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var promo = await db.ProductPromotions.SingleOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new NotFoundException("Oferta", id);
            promo.Cancel(clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(ct);
            var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == promo.ProductId, ct);
            return ToSummary(promo, product.Sku, product.Name, Today());
        }, cancellationToken);

    private async Task<List<ExpiringLotInsight>> ExpiringLotsAsync(
        DateOnly today,
        Dictionary<Guid, ProductRow> products,
        Dictionary<Guid, StockRow> stock,
        Dictionary<Guid, SalesRow> sales,
        Dictionary<Guid, Guid> promotions,
        CancellationToken ct)
    {
        var horizon = today.AddDays(LossPreventionRules.ExpirationHorizonDays);
        var productIds = products.Keys.ToArray();
        var lots = await db.StockLotBalances.AsNoTracking()
            .Where(l => l.QuantityOnHand > 0m && productIds.Contains(l.ProductId))
            .ToListAsync(ct);
        var warehouses = await db.Warehouses.AsNoTracking().ToDictionaryAsync(w => w.Id, w => w.Name, ct);

        var result = new List<ExpiringLotInsight>();
        foreach (var group in lots.GroupBy(l => l.ProductId))
        {
            var product = products[group.Key];
            var daily = sales.TryGetValue(group.Key, out var s) ? s.DailySales : 0m;
            var unitCost = stock.TryGetValue(group.Key, out var st) && st.UnitCost > 0m ? st.UnitCost : product.Cost ?? 0m;
            var projections = LossPreventionRules.ProjectLots(
                group.Select(l => new LossPreventionRules.LotInput(
                    l.Id, l.WarehouseId, warehouses.GetValueOrDefault(l.WarehouseId, "Bodega"), l.LotCode, l.ExpirationDate, l.QuantityOnHand)),
                daily, today);
            foreach (var p in projections.Where(p => p.Lot.ExpirationDate <= horizon))
            {
                var expired = p.DaysToExpire < 0;
                var discount = expired ? null
                    : LossPreventionRules.RecommendedDiscount(p.DaysToExpire, p.Lot.Quantity, p.QuantityAtRisk, product.Price, unitCost);
                decimal? offer = discount is { } d ? ProductPromotion.OfferPrice(product.Price, d) : null;
                var valueAtRisk = Round2(p.QuantityAtRisk * unitCost);
                var recoverable = offer is { } o ? Round2(p.QuantityAtRisk * o) : 0m;
                result.Add(new ExpiringLotInsight(
                    p.Lot.LotId, product.Id, product.Sku, product.Name, p.Lot.WarehouseId, p.Lot.WarehouseName,
                    p.Lot.LotCode, p.Lot.ExpirationDate, p.DaysToExpire, p.Lot.Quantity, unitCost, product.Price,
                    daily, p.ProjectedSold, p.QuantityAtRisk, valueAtRisk,
                    expired ? LossRiskSeverity.Critical : LossPreventionRules.Severity(p.DaysToExpire, p.Lot.Quantity, p.QuantityAtRisk),
                    discount, offer, ProductPromotion.MaxDiscountWithoutLoss(product.Price, unitCost), recoverable,
                    LossPreventionRules.ExpiringRecommendation(product.Name, p.Lot.LotCode, p.DaysToExpire, p.QuantityAtRisk, discount, offer, unitCost),
                    promotions.TryGetValue(product.Id, out var promoId) ? promoId : null));
            }
        }

        return result
            .OrderByDescending(l => l.Severity)
            .ThenByDescending(l => l.ValueAtRisk)
            .ThenBy(l => l.ExpirationDate)
            .ToList();
    }

    private async Task<List<IdleStockInsight>> IdleStockAsync(
        DateOnly today,
        Dictionary<Guid, ProductRow> products,
        Dictionary<Guid, StockRow> stock,
        Dictionary<Guid, SalesRow> sales,
        Dictionary<Guid, DateOnly> lastSales,
        Dictionary<Guid, Guid> promotions,
        CancellationToken ct)
    {
        // Solo cuenta como quieto lo que lleva en bodega al menos el período de observación.
        var since = today.AddDays(-LossPreventionRules.IdleDays);
        var firstEntries = await db.InventoryMovementLines.AsNoTracking()
            .Join(db.InventoryMovements.AsNoTracking().Where(m => m.Kind == InventoryMovementKind.Entrada),
                l => l.MovementId, m => m.Id, (l, m) => new { l.ProductId, m.MovementDate })
            .GroupBy(x => x.ProductId)
            .Select(g => new { ProductId = g.Key, First = g.Min(x => x.MovementDate) })
            .ToDictionaryAsync(x => x.ProductId, x => x.First, ct);

        var result = new List<IdleStockInsight>();
        foreach (var (productId, st) in stock)
        {
            if (st.Quantity <= 0m || !products.TryGetValue(productId, out var product) || sales.ContainsKey(productId)
                || !firstEntries.TryGetValue(productId, out var first) || first > since)
            {
                continue;
            }

            var last = lastSales.TryGetValue(productId, out var l) ? l : (DateOnly?)null;
            var days = last is { } d ? today.DayNumber - d.DayNumber : 9999;
            var unitCost = st.UnitCost > 0m ? st.UnitCost : product.Cost ?? 0m;
            var value = Round2(st.Quantity * unitCost);
            var discount = LossPreventionRules.IdleDiscount(product.Price, unitCost);
            decimal? offer = discount is { } dd ? ProductPromotion.OfferPrice(product.Price, dd) : null;
            result.Add(new IdleStockInsight(product.Id, product.Sku, product.Name, st.Quantity, unitCost, value, last, days,
                product.Price, discount, offer, LossPreventionRules.IdleRecommendation(days, value, discount, offer),
                promotions.TryGetValue(product.Id, out var promoId) ? promoId : null));
        }

        return result.OrderByDescending(i => i.Value).ToList();
    }

    private static List<CommercialDateInsight> CommercialDates(
        DateOnly today, Dictionary<Guid, ProductRow> products, Dictionary<Guid, StockRow> stock, Dictionary<Guid, SalesRow> sales)
    {
        // Candidatos: existencias que, al ritmo actual, duran más de 90 días (o no se venden).
        var candidates = stock
            .Where(s => s.Value.Quantity > 0m && products.ContainsKey(s.Key))
            .Select(s =>
            {
                var product = products[s.Key];
                var daily = sales.TryGetValue(s.Key, out var r) ? r.DailySales : 0m;
                decimal? daysOfStock = daily > 0m ? decimal.Round(s.Value.Quantity / daily, 0) : null;
                var unitCost = s.Value.UnitCost > 0m ? s.Value.UnitCost : product.Cost ?? 0m;
                return new CommercialCandidate(product.Id, product.Sku, product.Name, s.Value.Quantity, daysOfStock,
                    Round2(s.Value.Quantity * unitCost), LossPreventionRules.IdleDiscount(product.Price, unitCost));
            })
            .Where(c => c.DaysOfStock is null or > 90m)
            .OrderByDescending(c => c.Value)
            .Take(5)
            .ToList();

        return CommercialCalendar.Upcoming(today, 60)
            .Select(d => new CommercialDateInsight(d.Name, d.Date, d.Date.DayNumber - today.DayNumber, d.Tip, candidates))
            .ToList();
    }

    private IQueryable<SaleLineRow> SaleLines(DateOnly? since)
    {
        var movements = db.InventoryMovements.AsNoTracking()
            .Where(m => m.Kind == InventoryMovementKind.Salida && m.SourceModule == SalesModule);
        if (since is { } from)
        {
            movements = movements.Where(m => m.MovementDate >= from);
        }

        return db.InventoryMovementLines.AsNoTracking()
            .Join(movements, l => l.MovementId, m => m.Id, (l, m) => new SaleLineRow { ProductId = l.ProductId, Quantity = l.Quantity, Date = m.MovementDate });
    }

    private async Task<Dictionary<Guid, SalesRow>> SalesByProductAsync(DateOnly since, CancellationToken ct)
    {
        var rows = await SaleLines(since)
            .GroupBy(x => x.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.ProductId,
            r => new SalesRow(r.Quantity, Round4(r.Quantity / LossPreventionRules.SalesWindowDays)));
    }

    private async Task<Dictionary<Guid, DateOnly>> LastSaleByProductAsync(CancellationToken ct) =>
        await SaleLines(null)
            .GroupBy(x => x.ProductId)
            .Select(g => new { ProductId = g.Key, Last = g.Max(x => x.Date) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Last, ct);

    private async Task<Dictionary<Guid, StockRow>> StockByProductAsync(CancellationToken ct)
    {
        var balances = await db.StockBalances.AsNoTracking()
            .Where(b => b.QuantityOnHand > 0m)
            .Select(b => new { b.ProductId, b.QuantityOnHand, b.AverageCost })
            .ToListAsync(ct);
        return balances.GroupBy(b => b.ProductId).ToDictionary(g => g.Key, g => new StockRow(
            g.Sum(b => b.QuantityOnHand),
            WeightedCost(g.Select(b => (b.QuantityOnHand, b.AverageCost)), null)));
    }

    private async Task<Dictionary<Guid, Guid>> ActivePromotionIdsAsync(DateOnly today, CancellationToken ct) =>
        (await db.ProductPromotions.AsNoTracking()
            .Where(p => p.IsActive && p.ValidFrom <= today && p.ValidTo >= today)
            .Select(p => new { p.ProductId, p.Id })
            .ToListAsync(ct))
        .GroupBy(p => p.ProductId)
        .ToDictionary(g => g.Key, g => g.First().Id);

    private IQueryable<ProductPromotion> PromotionsQuery(bool activeOnly)
    {
        var query = db.ProductPromotions.AsNoTracking();
        if (activeOnly)
        {
            var today = Today();
            query = query.Where(p => p.IsActive && p.ValidTo >= today);
        }

        return query;
    }

    private async Task<decimal> UnitCostAsync(Product product, CancellationToken ct)
    {
        var balances = await db.StockBalances.AsNoTracking()
            .Where(b => b.ProductId == product.Id)
            .Select(b => new { b.QuantityOnHand, b.AverageCost })
            .ToListAsync(ct);
        return WeightedCost(balances.Select(b => (b.QuantityOnHand, b.AverageCost)), product.Cost);
    }

    private static decimal WeightedCost(IEnumerable<(decimal Quantity, decimal Cost)> balances, decimal? fallback)
    {
        var list = balances.Where(b => b.Quantity > 0m).ToList();
        var quantity = list.Sum(b => b.Quantity);
        return quantity > 0m ? Round4(list.Sum(b => b.Quantity * b.Cost) / quantity) : fallback ?? 0m;
    }

    private static PromotionSummary ToSummary(ProductPromotion p, string sku, string productName, DateOnly today) =>
        new(p.Id, p.ProductId, sku, productName, p.Name, p.Reason, p.DiscountPercent, p.UnitPrice, p.RegularPrice,
            p.ValidFrom, p.ValidTo, p.IsActive, p.IsEffectiveOn(today), p.CreatedAtUtc);

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), EcuadorTimeZone).DateTime);

    private static decimal Round2(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal Round4(decimal value) => decimal.Round(value, 4, MidpointRounding.AwayFromZero);

    private sealed record ProductRow(Guid Id, string Sku, string Name, decimal Price, decimal? Cost);

    private sealed record StockRow(decimal Quantity, decimal UnitCost);

    private sealed record SalesRow(decimal Quantity, decimal DailySales);

    private sealed class SaleLineRow
    {
        public Guid ProductId { get; init; }

        public decimal Quantity { get; init; }

        public DateOnly Date { get; init; }
    }
}
