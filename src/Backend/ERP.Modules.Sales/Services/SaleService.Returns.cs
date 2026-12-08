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
        var sale = await db.Sales.AsNoTracking().Include(s => s.Lines).SingleOrDefaultAsync(s => s.Id == id, ct)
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
                await ReturnSaleStockAsync(originalMovementId, request, sale.Lines.ToDictionary(l => l.Id), ct);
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
        var previous = await db.SaleReturnLines.AsNoTracking().Where(l => l.SaleId == id)
            .GroupBy(l => l.SaleLineId).Select(g => new { Id = g.Key, Quantity = g.Sum(l => l.Quantity) })
            .ToDictionaryAsync(l => l.Id, l => l.Quantity, ct);
        var corrected = request.Lines.Select(l =>
        {
            var original = originals.GetValueOrDefault(l.SaleLineId)
                ?? throw new NotFoundException("Línea de venta", l.SaleLineId);
            var allocation = SaleReturnAllocation.Calculate(original, previous.GetValueOrDefault(l.SaleLineId), l.Quantity);
            return SaleReturnLine.Create(request.CorrectionId, original, allocation);
        }).ToList();
        if (corrected.Count == originals.Count && corrected.All(l => l.Quantity == originals[l.SaleLineId].Quantity))
        {
            throw new DomainException("sale_return_requires_cancellation", "Use la anulación para corregir todas las cantidades originales.");
        }

        var movement = await ReturnSaleStockAsync(movementId, request, originals, ct);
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
        Dictionary<Guid, SaleLine> originals, CancellationToken ct)
    {
        if (movementId == Guid.Empty)
        {
            return null;
        }

        var tracked = (await inventoryReturns.GetOriginalProductIdsAsync(movementId, "sales", ct)).ToHashSet();
        var stockLines = request.Lines.Where(l => tracked.Contains(originals[l.SaleLineId].ProductId))
            .GroupBy(l => originals[l.SaleLineId].ProductId)
            .Select(g => new InventoryReturnLine(g.Key, g.Sum(l => l.Quantity),
                g.SelectMany(l => ToInventoryLots(l.Lots) ?? []).ToArray(),
                g.SelectMany(l => l.SerialNumbers ?? []).ToArray())).ToList();
        return stockLines.Count == 0 ? null : await inventoryReturns.RegisterReturnAsync(
            new InventoryReturnRequest(request.CorrectionId, movementId, "sales", request.Date, stockLines), ct);
    }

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
