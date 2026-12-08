using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Sales.Services;

public sealed partial class SaleService
{
    public Task<SaleReturnResponse> ReturnAsync(Guid id, ReturnSaleRequest request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (request.CorrectionId == Guid.Empty || request.Date == default || string.IsNullOrWhiteSpace(reason)
            || reason.Length > 200 || !request.RefundConfirmed || request.Lines is not { Count: > 0 }
            || request.Lines.Any(l => l is null || l.SaleLineId == Guid.Empty || l.Quantity <= 0m || decimal.Round(l.Quantity, 4) != l.Quantity)
            || request.Lines.Select(l => l.SaleLineId).Distinct().Count() != request.Lines.Count)
        {
            throw new DomainException("sale_return_invalid", "Indique fecha, motivo, confirmación del reintegro y cantidades válidas por línea original.");
        }

        return db.InSharedTenantTransactionAsync(sharedTransaction, token => RegisterSaleReturnAsync(id, request, reason, token), ct);
    }

    private async Task<SaleReturnResponse> RegisterSaleReturnAsync(Guid id, ReturnSaleRequest request, string reason, CancellationToken ct)
    {
        var tenantId = tenant.RequireTenantId();
        var key = $"{tenantId:D}|sales:return:{request.CorrectionId:D}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        await LockSaleCorrectionsAsync(id, ct);
        var sale = await db.Sales.AsNoTracking()
            .Include(s => s.Lines).ThenInclude(l => l.Components)
            .AsSplitQuery()
            .SingleOrDefaultAsync(s => s.Id == id, ct)
            ?? throw new NotFoundException("Venta", id);
        var known = await db.SaleReturns.AsNoTracking().Include(r => r.Lines).SingleOrDefaultAsync(r => r.Id == request.CorrectionId, ct);
        if (known is not null)
        {
            var requested = request.Lines.OrderBy(l => l.SaleLineId)
                .Select(l => new ReturnSaleLineRequest(l.SaleLineId, l.Quantity));
            var recorded = known.Lines.OrderBy(l => l.SaleLineId).Select(l => new ReturnSaleLineRequest(l.SaleLineId, l.Quantity));
            if (known.SaleId != id || known.ReturnDate != request.Date || known.Reason != reason || !requested.SequenceEqual(recorded))
            {
                throw new ConflictException("sale_return_idempotency_conflict", "El identificador ya pertenece a otra devolución.");
            }

            if (known.StockMovementId.HasValue && sale.StockMovementId is { } originalMovementId)
            {
                await ReturnSaleStockAsync(originalMovementId, request, sale.Lines.ToDictionary(l => l.Id),
                    known.Lines.ToDictionary(l => l.SaleLineId), [], replay: true, ct);
            }

            return ToReturnResponse(known, alreadyProcessed: true);
        }

        if (sale.Status != SaleStatus.Confirmed || sale.JournalEntryId is not { } journalId || sale.StockMovementId is not { } movementId
            || sale.ElectronicStatus != "NotRequested")
        {
            throw new DomainException("sale_return_history_missing", "La devolución requiere una venta confirmada sin emisión electrónica solicitada.");
        }

        if (request.Date < sale.SaleDate || request.Date.Year != sale.SaleDate.Year || request.Date.Month != sale.SaleDate.Month)
        {
            throw new DomainException("sale_return_date_invalid", "Ingrese una fecha igual o posterior a la venta, dentro del mismo período mensual.");
        }

        await RequireNoCollectionsForCorrectionAsync(id, ct);
        var originals = sale.Lines.ToDictionary(l => l.Id);
        var requestedIds = request.Lines.Select(l => l.SaleLineId).ToArray();
        var previous = (await db.SaleReturnLines.AsNoTracking()
            .Where(l => l.SaleId == id && requestedIds.Contains(l.SaleLineId)).ToListAsync(ct))
            .ToLookup(l => l.SaleLineId);
        var corrected = request.Lines.Select(l =>
        {
            var original = originals.GetValueOrDefault(l.SaleLineId)
                ?? throw new NotFoundException("Línea de venta", l.SaleLineId);
            var allocation = SaleReturnAllocation.Calculate(original, previous[l.SaleLineId].Sum(row => row.Quantity), l.Quantity);
            return SaleReturnLine.Create(request.CorrectionId, original, allocation);
        }).ToList();
        if (corrected.Count == originals.Count && corrected.All(l => l.Quantity == originals[l.SaleLineId].Quantity))
        {
            throw new DomainException("sale_return_requires_cancellation", "Use la anulación para corregir todas las cantidades originales.");
        }

        var priorLots = requestedIds.ToDictionary(id => id,
            id => previous[id].SelectMany(l => ReadLots(l.LotAllocationsJson)).ToArray());
        var movement = await ReturnSaleStockAsync(movementId, request, originals,
            corrected.ToDictionary(l => l.SaleLineId), priorLots, replay: false, ct);
        var amounts = new SaleReturnPostingAmounts(corrected.Sum(l => l.Subtotal), corrected.Sum(l => l.Tax), movement?.TotalCost ?? 0m);
        Guid? correctionJournalId = null;
        if (amounts.Subtotal == 0m && amounts.Tax == 0m && amounts.StockCost == 0m)
        {
            await accounting.ValidateZeroSaleReturnAsync(journalId, request.Date, ct);
        }
        else
        {
            var posting = await accounting.PostSaleReturnAsync(journalId, request.Date,
                $"NC-SIM-{request.CorrectionId:N} · {reason}", request.CorrectionId, amounts, ct);
            correctionJournalId = posting.JournalEntryId;
        }

        var correction = SaleReturn.Create(request.CorrectionId, sale, request.Date, reason, movement?.MovementId,
            correctionJournalId, amounts.StockCost, clock.GetUtcNow(), tenant.UserId, corrected);
        db.SaleReturns.Add(correction);
        await db.SaveChangesAsync(ct);
        return ToReturnResponse(correction, alreadyProcessed: false);
    }

    private async Task<InventoryMovementResult?> ReturnSaleStockAsync(Guid movementId, ReturnSaleRequest request,
        Dictionary<Guid, SaleLine> originals, Dictionary<Guid, SaleReturnLine> corrections,
        Dictionary<Guid, SaleLotAllocation[]> priorLots, bool replay, CancellationToken ct)
    {
        if (movementId == Guid.Empty)
        {
            return null;
        }

        var tracked = (await inventoryReturns.GetOriginalProductIdsAsync(movementId, "sales", ct)).ToHashSet();
        var expanded = new List<(Guid ProductId, decimal Quantity, InventoryLotAllocation[]? Lots, IReadOnlyList<string>? Serials)>();
        foreach (var l in request.Lines)
        {
            var original = originals[l.SaleLineId];
            var corrected = corrections[l.SaleLineId];
            var originalLots = ReadLots(original.LotAllocationsJson);
            var previouslyReturned = priorLots.GetValueOrDefault(l.SaleLineId) ?? [];
            var recordedLots = replay ? ReadLots(corrected.LotAllocationsJson) : [];
            var applied = new List<SaleLotAllocation>();
            if (original.Components.Count > 0)
            {
                if (l.Lots is { Count: > 0 } || l.SerialNumbers is { Count: > 0 })
                {
                    throw new DomainException("sale_kit_direct_tracking_not_allowed",
                        "Los kits no admiten lotes ni números de serie directos en la devolución.");
                }

                foreach (var comp in original.Components)
                {
                    if (!tracked.Contains(comp.ComponentProductId))
                    {
                        continue;
                    }

                    var compQty = l.Quantity * comp.QuantityPerKit;
                    if (compQty <= 0m || decimal.Round(compQty, 4) != compQty)
                    {
                        throw new DomainException("sale_return_kit_component_scale",
                            $"La cantidad a devolver del componente '{comp.ComponentName}' supera los 4 decimales permitidos.");
                    }

                    var lots = ResolveLineLots(comp.ComponentProductId, compQty, null);
                    if (lots is not null)
                        applied.AddRange(lots);
                    expanded.Add((comp.ComponentProductId, compQty, ToInventoryAllocations(lots), null));
                }
            }
            else if (tracked.Contains(original.ProductId))
            {
                var requested = ToInventoryLots(l.Lots);
                var lots = ResolveLineLots(original.ProductId, l.Quantity, requested);
                if (lots is not null)
                    applied.AddRange(lots);
                expanded.Add((original.ProductId, l.Quantity, ToInventoryAllocations(lots) ?? requested, l.SerialNumbers));
            }

            if (!replay && applied.Count > 0)
                corrected.LotAllocationsJson = System.Text.Json.JsonSerializer.Serialize(applied);

            List<SaleLotAllocation>? ResolveLineLots(Guid productId, decimal quantity, InventoryLotAllocation[]? requested)
            {
                if (!originalLots.Any(lot => lot.ProductId == productId))
                    return null;

                var lots = replay
                    ? recordedLots.Where(lot => lot.ProductId == productId).ToList()
                    : AllocateReturnLots(productId, quantity, originalLots, previouslyReturned, requested);
                if (replay && requested is { Length: > 0 }
                    && !NormalizeReturnLots(productId, requested).OrderBy(lot => lot.LotCode, StringComparer.Ordinal)
                        .SequenceEqual(lots.OrderBy(lot => lot.LotCode, StringComparer.Ordinal)))
                {
                    throw new ConflictException("sale_return_idempotency_conflict", "El identificador ya pertenece a una devolución con otros lotes.");
                }

                return lots;
            }
        }

        var stockLines = expanded
            .GroupBy(x => x.ProductId)
            .Select(g =>
            {
                var lots = g.SelectMany(x => x.Lots ?? [])
                    .GroupBy(lot => lot.LotCode, StringComparer.Ordinal)
                    .Select(lot => new InventoryLotAllocation(lot.Key, lot.Sum(item => item.Quantity)))
                    .ToArray();
                var serials = g.SelectMany(x => x.Serials ?? []).ToArray();
                return new InventoryReturnLine(
                    g.Key,
                    g.Sum(x => x.Quantity),
                    lots.Length > 0 ? lots : null,
                    serials.Length > 0 ? serials : null);
            })
            .ToList();
        return stockLines.Count == 0 ? null : await inventoryReturns.RegisterReturnAsync(
            new InventoryReturnRequest(request.CorrectionId, movementId, "sales", request.Date, stockLines), ct);
    }

    private static InventoryLotAllocation[]? ToInventoryAllocations(List<SaleLotAllocation>? lots) =>
        lots?.Select(lot => new InventoryLotAllocation(lot.LotCode, lot.Quantity)).ToArray();

    private static InventoryLotAllocation[]? ToInventoryLots(IReadOnlyList<SaleLotRequest>? lots) =>
        lots?.Select(lot => lot is null
            ? throw new DomainException("sale_tracking_invalid_lot", "Indique un lote válido.")
            : new InventoryLotAllocation(lot.LotCode, lot.Quantity)).ToArray();

    private Task<int> LockSaleCorrectionsAsync(Guid saleId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"{tenant.RequireTenantId():D}|sales:correction|{saleId:D}"}, 0))", ct);

    private static SaleReturnResponse ToReturnResponse(SaleReturn correction, bool alreadyProcessed)
    {
        var lines = correction.Lines.OrderBy(l => l.SaleLineId)
            .Select(l => new SaleReturnLineResponse(l.SaleLineId, l.Quantity, l.Subtotal, l.Tax, l.Discount)).ToList();
        var subtotal = lines.Sum(l => l.Subtotal);
        var tax = lines.Sum(l => l.Tax);
        var note = new SimulatedSaleCreditNote($"NC-SIM-{correction.Id:N}", "Simulada", correction.SaleId,
            correction.ReturnDate, subtotal, tax, subtotal + tax);
        return new SaleReturnResponse(correction.SaleId, correction.Id, correction.StockMovementId,
            correction.JournalEntryId, correction.StockCost, note, lines, alreadyProcessed);
    }
}
