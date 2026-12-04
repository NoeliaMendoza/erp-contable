using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

public sealed class ProductionOrderService(InventoryDbContext db, ITenantContext tenant, TimeProvider clock,
    SharedTenantTransactionContext shared, InventoryStockService stock, IProductionAccountingService accounting,
    IAccountingPostingService posting, IAccountingPeriodService periods)
{
    public Task<PagedResult<ProductionOrderSummary>> ListAsync(PageRequest page, string? status, DateOnly? from, DateOnly? to, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            if (from > to) { throw new DomainException("production_date_invalid", "La fecha inicial no puede superar la final."); }
            var query = db.ProductionOrders.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<ProductionOrderStatus>(status, true, out var parsed) || !Enum.IsDefined(parsed))
                { throw new DomainException("production_status_invalid", "Use Draft, Completed o Cancelled."); }
                query = query.Where(o => o.Status == parsed);
            }
            if (from.HasValue) { query = query.Where(o => o.Date >= from); }
            if (to.HasValue) { query = query.Where(o => o.Date <= to); }
            var count = await query.CountAsync(token);
            var rows = await Summaries(query.OrderByDescending(o => o.Date).ThenByDescending(o => o.Id).Skip(page.Skip).Take(page.SafePageSize)).ToListAsync(token);
            return new PagedResult<ProductionOrderSummary>(rows, count, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<ProductionOrderResponse> GetAsync(Guid id, CancellationToken ct) => db.InTenantTransactionAsync(shared, token => DetailAsync(id, false, token), ct);

    public Task<ProductionOrderResponse> CreateAsync(CreateProductionOrderRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            await LockOrderAsync(request.Id, token);
            var existing = await db.ProductionOrders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == request.Id, token);
            if (existing is not null)
            {
                if (existing.RecipeId != request.RecipeId || existing.WarehouseId != request.WarehouseId || existing.Date != request.Date || existing.PlannedQuantity != request.Quantity)
                { throw new ConflictException("production_order_id_conflict", "El identificador ya corresponde a otra orden."); }
                return await DetailAsync(existing.Id, true, token);
            }
            var recipe = await db.ProductionRecipes.FromSqlInterpolated($"SELECT * FROM inventory.production_recipes WHERE id = {request.RecipeId} FOR SHARE")
                .AsNoTracking().Include(r => r.Components).SingleOrDefaultAsync(token)
                ?? throw new NotFoundException("Versión de receta", request.RecipeId);
            if (!recipe.IsActive) { throw new DomainException("production_recipe_inactive", "Use una versión activa para crear una orden nueva."); }
            await ProductionQueries.EnsureWarehouseAsync(db, request.WarehouseId, token);
            await ProductionQueries.EnsureProductsAsync(db, recipe.Components.Select(c => c.ProductId).Append(recipe.ProductId), token);
            var ids = recipe.Components.Select(c => c.ProductId).ToArray();
            var costs = await db.StockBalances.AsNoTracking().Where(b => b.WarehouseId == request.WarehouseId && ids.Contains(b.ProductId))
                .ToDictionaryAsync(b => b.ProductId, b => b.AverageCost, token);
            var order = ProductionOrder.Create(request.Id, recipe, request.WarehouseId, request.Date, request.Quantity, costs, clock.GetUtcNow(), tenant.UserId);
            db.ProductionOrders.Add(order);
            await db.SaveChangesAsync(token);
            return await DetailAsync(order.Id, false, token);
        }, ct);

    public Task<ProductionOrderResponse> CompleteAsync(Guid id, CompleteProductionOrderRequest request, CancellationToken ct)
    {
        var materials = ValidateCompletion(request);
        var fingerprint = Hash(new
        {
            request.OperationId,
            request.Date,
            Quantity = Q(request.Quantity),
            Overhead = M(request.OverheadCost),
            Materials = materials.Select(l => new { l.ProductId, Quantity = Q(l.Quantity) })
        });
        return db.InSharedTenantTransactionAsync(shared, async token =>
        {
            await LockOrderAsync(id, token);
            var order = await LoadOrderAsync(id, token);
            if (order.Status != ProductionOrderStatus.Draft)
            {
                if (order.CompletionFingerprint != fingerprint) { throw new ConflictException("production_completion_conflict", "La orden ya se cerró con otros datos."); }
                return await DetailAsync(id, true, token);
            }
            if (request.Date < order.Date || !order.Materials.Select(m => m.ProductId).Order().SequenceEqual(materials.Select(m => m.ProductId)))
            { throw new DomainException("production_completion_invalid", "Indique todos los componentes de la receta (cero si no se usó) y una fecha no anterior a la orden."); }
            var recipe = await db.ProductionRecipes.AsNoTracking().SingleAsync(r => r.Id == order.RecipeId, token);
            await periods.RequireOpenForPostingAsync(request.Date, token);
            await accounting.ValidateAsync(recipe.Accounts, request.OverheadCost > 0m, token);
            await ProductionQueries.EnsureWarehouseAsync(db, order.WarehouseId, token);
            await ProductionQueries.EnsureProductsAsync(db, materials.Select(m => m.ProductId).Append(order.ProductId), token);
            var balances = await LockBalancesAsync(order, token);
            foreach (var component in recipe.Components) { ProductionRules.Expected(component.Quantity, request.Quantity, recipe.Yield, 0m); }
            var estimatedActual = materials.Sum(m => ProductionRules.Money(StockBalance.RoundAmount(m.Quantity * balances[m.ProductId].AverageCost)));
            if (ProductionRules.Money(estimatedActual + request.OverheadCost) <= 0m)
            { throw new DomainException("production_cost_invalid", "El costo total de producción debe ser positivo."); }
            var consumption = await stock.RegisterProductionAsync(new InventoryMovementRequest($"production:consumption:{order.Id:D}",
                "production", "consumption", order.Id, order.WarehouseId, InventoryMovementKind.Salida, request.Date,
                materials.Where(m => m.Quantity > 0m).Select(m => new InventoryMovementLine(m.ProductId, m.Quantity, null)).ToList()), null, token);
            var cost = ProductionRules.Money(consumption.TotalCost + request.OverheadCost);
            var receipt = await stock.RegisterProductionAsync(new InventoryMovementRequest($"production:finished:{order.Id:D}",
                "production", "finished", order.Id, order.WarehouseId, InventoryMovementKind.Entrada, request.Date,
                [new InventoryMovementLine(order.ProductId, request.Quantity, decimal.Round(cost / request.Quantity, 4, MidpointRounding.AwayFromZero))]), cost, token);
            var journal = await accounting.PostAsync(order.Id, request.Date, recipe.Accounts, consumption.TotalCost, request.OverheadCost, token);
            var movementLines = await db.InventoryMovementLines.AsNoTracking().Where(l => l.MovementId == consumption.MovementId).ToDictionaryAsync(l => l.ProductId, token);
            var actuals = materials.ToDictionary(m => m.ProductId, m => (m.Quantity, movementLines.GetValueOrDefault(m.ProductId)?.UnitCost ?? 0m,
                movementLines.GetValueOrDefault(m.ProductId)?.LineCost ?? 0m));
            order.Complete(request.Date, request.Quantity, request.OverheadCost, consumption.MovementId, receipt.MovementId, journal.JournalEntryId,
                actuals, fingerprint, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(token);
            return await DetailAsync(id, false, token);
        }, ct);
    }

    public Task<ProductionOrderResponse> CancelAsync(Guid id, CancelProductionOrderRequest request, CancellationToken ct)
    {
        if (request.OperationId == Guid.Empty) { throw new DomainException("production_cancellation_invalid", "Conserve un identificador de anulación válido."); }
        ProductionRules.Date(request.Date);
        var reason = ProductionRules.Text(request.Reason, 300);
        var fingerprint = Hash(new { request.OperationId, request.Date, Reason = reason });
        return db.InSharedTenantTransactionAsync(shared, async token =>
        {
            await LockOrderAsync(id, token);
            var order = await LoadOrderAsync(id, token);
            if (order.Status == ProductionOrderStatus.Cancelled)
            {
                if (order.CancellationFingerprint != fingerprint) { throw new ConflictException("production_cancellation_conflict", "La orden ya se anuló con otros datos."); }
                return await DetailAsync(id, true, token);
            }
            if (order.Status != ProductionOrderStatus.Completed || request.Date < order.CompletionDate)
            { throw new DomainException("production_cancellation_invalid", "Solo se anula una orden terminada, con fecha no anterior al cierre."); }
            await periods.RequireOpenForPostingAsync(request.Date, token);
            await LockBalancesAsync(order, token);
            var receiptReturn = await stock.ReverseProductionAsync(order.Id, order.ReceiptMovementId!.Value, request.OperationId, request.Date, token);
            var consumptionReturn = await stock.ReverseProductionAsync(order.Id, order.ConsumptionMovementId!.Value, request.OperationId, request.Date, token);
            var reversal = await posting.ReverseAsync(order.JournalEntryId!.Value, request.Date, reason, $"production:cancel:{order.Id:D}", token);
            order.Cancel(request.Date, reason, fingerprint, consumptionReturn.MovementId, receiptReturn.MovementId, reversal.JournalEntryId, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(token);
            return await DetailAsync(id, false, token);
        }, ct);
    }

    private async Task<Dictionary<Guid, StockBalance>> LockBalancesAsync(ProductionOrder order, CancellationToken ct)
    {
        var ids = order.Materials.Select(m => m.ProductId).Append(order.ProductId).Distinct().Order().ToArray();
        foreach (var id in ids) { await stock.EnsureBalanceAsync(order.TenantId, id, order.WarehouseId, ct); }
        return await db.StockBalances.FromSqlInterpolated($"SELECT * FROM inventory.stock_balances WHERE warehouse_id = {order.WarehouseId} AND product_id = ANY({ids}) ORDER BY product_id FOR UPDATE")
            .AsNoTracking().ToDictionaryAsync(b => b.ProductId, ct);
    }

    private async Task<ProductionOrder> LoadOrderAsync(Guid id, CancellationToken ct) =>
        await db.ProductionOrders.Include(o => o.Materials).SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("Orden de producción", id);
    private Task<int> LockOrderAsync(Guid id, CancellationToken ct) => db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({$"production-order:{tenant.RequireTenantId():D}:{id:D}"}, 0))", ct);

    private static List<ProductionComponentInput> ValidateCompletion(CompleteProductionOrderRequest request)
    {
        if (request.OperationId == Guid.Empty || request.Materials is not { Count: > 0 and <= 100 }
            || request.Materials.Any(m => m is null || m.ProductId == Guid.Empty) || request.Materials.All(m => m.Quantity == 0m)
            || request.Materials.Select(m => m.ProductId).Distinct().Count() != request.Materials.Count)
        { throw new DomainException("production_completion_invalid", "Indique una operación y consumos reales sin productos repetidos; al menos un consumo debe ser positivo."); }
        ProductionRules.Date(request.Date); ProductionRules.Quantity(request.Quantity); ProductionRules.Money(request.OverheadCost);
        foreach (var m in request.Materials) { ProductionRules.Quantity(m.Quantity, true); }
        return request.Materials.OrderBy(m => m.ProductId).ToList();
    }

    private IQueryable<ProductionOrderSummary> Summaries(IQueryable<ProductionOrder> orders) =>
        from o in orders
        join r in db.ProductionRecipes on o.RecipeId equals r.Id
        join p in db.Products on o.ProductId equals p.Id
        join w in db.Warehouses on o.WarehouseId equals w.Id
        select new ProductionOrderSummary(o.Id, o.RecipeId, r.Code, r.Version, o.ProductId, p.Sku, p.Name, o.WarehouseId, w.Name,
            o.Date, o.Status.ToString(), o.PlannedQuantity, o.Materials.Sum(m => m.ExpectedCost) + o.ExpectedOverheadCost, o.ActualQuantity, o.TotalCost, o.CreatedAtUtc);

    private async Task<ProductionOrderResponse> DetailAsync(Guid id, bool alreadyProcessed, CancellationToken ct)
    {
        var order = await db.ProductionOrders.AsNoTracking().Include(o => o.Materials).SingleOrDefaultAsync(o => o.Id == id, ct)
            ?? throw new NotFoundException("Orden de producción", id);
        var summary = await Summaries(db.ProductionOrders.AsNoTracking().Where(o => o.Id == id)).SingleAsync(ct);
        var recipe = await db.ProductionRecipes.AsNoTracking().Include(r => r.Components).SingleAsync(r => r.Id == order.RecipeId, ct);
        var ids = order.Materials.Select(m => m.ProductId).ToArray();
        var products = await ProductionQueries.Products(db, db.Products.Where(p => ids.Contains(p.Id))).ToDictionaryAsync(p => p.Id, ct);
        var balances = await db.StockBalances.AsNoTracking().Where(b => b.WarehouseId == order.WarehouseId && ids.Contains(b.ProductId)).ToDictionaryAsync(b => b.ProductId, ct);
        var lines = order.Materials.OrderBy(m => m.ProductId).Select(m =>
        {
            var product = products[m.ProductId];
            decimal? available = order.Status == ProductionOrderStatus.Draft ? balances.GetValueOrDefault(m.ProductId)?.Available ?? 0m : null;
            decimal? loss = m.ActualQuantity.HasValue ? Math.Max(0m, m.ActualQuantity.Value - ProductionRules.Expected(recipe.Components.Single(c => c.ProductId == m.ProductId).Quantity, order.ActualQuantity!.Value, recipe.Yield, 0m)) : null;
            return new ProductionMaterialResponse(m.ProductId, product.Code, product.Name, product.Unit, m.ExpectedQuantity, m.ExpectedUnitCost, m.ExpectedCost,
                available, available.HasValue ? Math.Max(0m, m.ExpectedQuantity - available.Value) : null, m.ActualQuantity, m.ActualUnitCost, m.ActualCost,
                m.ActualQuantity - m.ExpectedQuantity, loss);
        }).ToList();
        return new ProductionOrderResponse(summary, lines, order.ExpectedOverheadCost, order.OverheadCost, order.MaterialCost, order.UnitCost,
            order.TotalCost - summary.ExpectedCost, order.ActualQuantity - order.PlannedQuantity, order.CompletionDate, order.ConsumptionMovementId,
            order.ReceiptMovementId, order.JournalEntryId, order.CompletedAtUtc, order.CompletedBy, order.CancellationDate, order.CancellationReason,
            order.ConsumptionReturnId, order.ReceiptReturnId, order.ReversalJournalEntryId, order.CancelledAtUtc, order.CancelledBy, order.CreatedBy, alreadyProcessed);
    }

    private static string Q(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    private static string M(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
}
