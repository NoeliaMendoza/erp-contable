using ERP.BuildingBlocks.Domain;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

public sealed partial class InventoryStockService
{
    private const string ReturnDocumentType = "stock-return";

    public Task<IReadOnlyList<Guid>> GetOriginalProductIdsAsync(Guid originalMovementId, string sourceModule, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<Guid>>(sharedTransaction, async ct =>
        {
            var source = Sources[sourceModule];
            var movement = await db.InventoryMovements.AsNoTracking().Include(m => m.Lines)
                .SingleOrDefaultAsync(m => m.Id == originalMovementId && m.SourceModule == sourceModule
                    && m.SourceDocumentType == source.DocumentType && m.Kind == source.Kind, ct)
                ?? throw new NotFoundException("Movimiento original", originalMovementId);
            return movement.Lines.Select(l => l.ProductId).ToList();
        }, cancellationToken);

    public Task<InventoryMovementResult> RegisterReturnAsync(InventoryReturnRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CorrectionId == Guid.Empty || request.OriginalMovementId == Guid.Empty
            || request.Date == default || request.SourceModule is not ("sales" or "purchases")
            || request.Lines is null || request.ReturnAll != (request.Lines.Count == 0)
            || request.Lines.Any(l => l is null || l.ProductId == Guid.Empty || !StockBalance.IsValidQuantity(l.Quantity))
            || request.Lines.Select(l => l.ProductId).Distinct().Count() != request.Lines.Count)
        {
            throw new DomainException("inventory_return_invalid",
                "La devolución requiere el origen, la fecha y cantidades válidas sin artículos repetidos.");
        }

        if (!sharedTransaction.IsActive)
        {
            throw new InvalidOperationException("La devolución requiere la transacción compartida de Compras o Ventas.");
        }

        return db.InTenantTransactionAsync(sharedTransaction, ct => RegisterReturnCoreAsync(request, ct), cancellationToken);
    }

    internal async Task<InventoryMovementResult> ReverseProductionAsync(Guid orderId, Guid movementId, Guid correctionId, DateOnly date, CancellationToken ct)
    {
        if (!sharedTransaction.IsActive) { throw new InvalidOperationException("Anular producción requiere una transacción compartida."); }
        var original = await db.InventoryMovements.AsNoTracking().SingleOrDefaultAsync(m => m.Id == movementId
            && m.SourceModule == "production" && m.SourceDocumentId == orderId, ct)
            ?? throw new NotFoundException("Movimiento de producción", movementId);
        if (!((original.SourceDocumentType == "consumption" && original.Kind == InventoryMovementKind.Salida)
            || (original.SourceDocumentType == "finished" && original.Kind == InventoryMovementKind.Entrada)))
        { throw new DomainException("production_cancellation_invalid", "El movimiento no es un consumo o terminado de esta orden."); }
        return await RegisterReturnCoreAsync(new InventoryReturnRequest(correctionId, movementId, "production", date, [], true),
            ct, (original.SourceDocumentType, original.Kind));
    }

    private async Task<InventoryMovementResult> RegisterReturnCoreAsync(InventoryReturnRequest request, CancellationToken ct,
        (string DocumentType, InventoryMovementKind Kind)? productionSource = null)
    {
        var tenantId = tenant.RequireTenantId();
        var key = $"{request.SourceModule}:{ReturnDocumentType}:{request.CorrectionId:D}" + (productionSource.HasValue ? $":{request.OriginalMovementId:D}" : string.Empty);
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"{tenantId:D}|{key}"}, 0))", ct);
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"{tenantId:D}|stock-return-origin|{request.OriginalMovementId:D}"}, 0))", ct);

        var source = productionSource ?? Sources[request.SourceModule];
        var original = await db.InventoryMovements.AsNoTracking().Include(m => m.Lines)
            .SingleOrDefaultAsync(m => m.Id == request.OriginalMovementId && m.SourceModule == request.SourceModule
                && m.SourceDocumentType == source.DocumentType && m.Kind == source.Kind, ct)
            ?? throw new NotFoundException("Movimiento original", request.OriginalMovementId);

        var originalLines = original.Lines.ToDictionary(l => l.ProductId);
        var isEntry = source.Kind == InventoryMovementKind.Salida;
        var requestedLines = request.ReturnAll
            ? original.Lines.Select(l => new InventoryReturnLine(l.ProductId, l.Quantity))
            : request.Lines;
        var lines = requestedLines.OrderBy(l => l.ProductId).Select(l =>
        {
            if (!originalLines.TryGetValue(l.ProductId, out var origin) || origin.UnitCost is not { } historicalCost)
            {
                throw new DomainException("inventory_return_history_missing",
                    "El artículo no tiene una línea con costo verificable en el movimiento original.");
            }

            return new InventoryMovementLine(l.ProductId, l.Quantity, isEntry ? historicalCost : null);
        }).ToList();

        // La corrección se identifica por su clave. La referencia del kardex apunta al movimiento original.
        var movementRequest = new InventoryMovementRequest(key, request.SourceModule, ReturnDocumentType,
            original.Id, original.WarehouseId, isEntry ? InventoryMovementKind.Entrada : InventoryMovementKind.Salida,
            request.Date, lines);
        var existing = await db.InventoryMovements.AsNoTracking().Include(m => m.Lines)
            .SingleOrDefaultAsync(m => m.IdempotencyKey == key, ct);
        if (existing is not null)
        {
            return existing.HasSameContentAs(movementRequest)
                ? new InventoryMovementResult(existing.Id, true, existing.TotalCost)
                : throw new ConflictException("inventory_idempotency_conflict", "La clave identifica otra devolución.");
        }

        if (request.Date < original.MovementDate)
        {
            throw new DomainException("inventory_return_date_invalid", "La fecha de devolución no puede preceder al movimiento original.");
        }

        var previous = await (
                from line in db.InventoryMovementLines.AsNoTracking()
                join movement in db.InventoryMovements.AsNoTracking() on line.MovementId equals movement.Id
                where movement.SourceModule == request.SourceModule && movement.SourceDocumentType == ReturnDocumentType
                    && movement.SourceDocumentId == original.Id
                group line by line.ProductId into product
                select new { ProductId = product.Key, Quantity = product.Sum(l => l.Quantity), Cost = product.Sum(l => l.LineCost) })
            .ToDictionaryAsync(l => l.ProductId, ct);

        var balances = await LockBalancesAsync(tenantId, movementRequest, ct);
        var correction = InventoryMovement.Create(Guid.CreateVersion7(), tenantId, movementRequest, clock.GetUtcNow(), tenant.UserId);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var origin = originalLines[line.ProductId];
            var returned = previous.GetValueOrDefault(line.ProductId);
            var cumulativeQuantity = (returned?.Quantity ?? 0m) + line.Quantity;
            if (cumulativeQuantity > origin.Quantity)
            {
                throw new DomainException("inventory_return_quantity_exceeded", "La cantidad supera lo pendiente por devolver.");
            }

            var cumulativeCost = StockBalance.RoundAmount(origin.LineCost * (cumulativeQuantity / origin.Quantity));
            var cost = cumulativeCost - (returned?.Cost ?? 0m);
            var change = balances[line.ProductId].ApplyReturn(line.Quantity, origin.UnitCost!.Value, cost, isEntry, productionSource.HasValue);
            correction.AddLine(InventoryMovementLineEntity.Create(tenantId, correction.Id, i + 1, line.ProductId, line.Quantity, change));
        }

        db.InventoryMovements.Add(correction);
        await db.SaveChangesAsync(ct);
        return new InventoryMovementResult(correction.Id, false, correction.TotalCost);
    }
}
