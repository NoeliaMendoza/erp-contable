using ERP.BuildingBlocks.Domain;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Inventory.Services;

public sealed partial class InventoryStockService
{
    public Task<WarehouseSummary?> GetWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<WarehouseSummary?>(async ct =>
        {
            var warehouse = await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == warehouseId, ct);
            return warehouse is null ? null : ToSummary(warehouse);
        }, cancellationToken);

    private static InventoryMovementResult ToMovementResult(InventoryMovement movement, bool alreadyProcessed)
    {
        var lineResults = movement.Lines
            .OrderBy(l => l.LineNumber)
            .Select(l => new InventoryMovementLineResult(
                l.ProductId,
                l.Quantity,
                l.UnitCost ?? 0m,
                l.LineCost,
                l.Lots
                    .OrderBy(lot => lot.ExpirationDate)
                    .ThenBy(lot => lot.LotCode, StringComparer.Ordinal)
                    .Select(lot => new InventoryLotAllocation(lot.LotCode, lot.Quantity, lot.ExpirationDate))
                    .ToList(),
                l.Serials
                    .OrderBy(s => s.SerialNumber, StringComparer.Ordinal)
                    .Select(s => s.SerialNumber)
                    .ToList()))
            .ToList();
        return new InventoryMovementResult(movement.Id, alreadyProcessed, movement.TotalCost,
            lineResults.Any(l => l.Lots.Count > 0 || l.SerialNumbers.Count > 0) ? lineResults : null);
    }

    private async Task ApplyMovementTraceabilityAsync(
        Guid tenantId,
        InventoryMovementRequest request,
        InventoryMovement movement,
        InventoryMovementLine line,
        InventoryMovementLineEntity movementLine,
        InventoryTrackingMode mode,
        decimal appliedUnitCost,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        switch (mode)
        {
            case InventoryTrackingMode.None:
                if (line.Lots is { Count: > 0 } || line.SerialNumbers is { Count: > 0 })
                {
                    throw new DomainException("inventory_tracking_not_enabled",
                        "El artículo no tiene configurada trazabilidad por lote ni por número de serie.");
                }

                return;

            case InventoryTrackingMode.Lot:
                if (line.SerialNumbers is { Count: > 0 })
                {
                    throw new DomainException("inventory_serial_not_enabled",
                        "El artículo controla lotes, no números de serie.");
                }

                if (request.Kind == InventoryMovementKind.Entrada)
                {
                    await ReceiveLotsAsync(tenantId, request.WarehouseId, movement.Id, movementLine, line, appliedUnitCost, nowUtc, ct);
                }
                else
                {
                    await IssueLotsAsync(tenantId, request.WarehouseId, request.MovementDate, movement.Id, movementLine, line, nowUtc, ct);
                }

                return;

            case InventoryTrackingMode.Serial:
                if (line.Lots is { Count: > 0 })
                {
                    throw new DomainException("inventory_lot_not_enabled",
                        "El artículo controla números de serie, no lotes.");
                }

                EnsureWholeSerialQuantity(line.Quantity);
                if (request.Kind == InventoryMovementKind.Entrada)
                {
                    await ReceiveSerialsAsync(tenantId, request.WarehouseId, movement.Id, movementLine, line, appliedUnitCost, nowUtc, ct);
                }
                else
                {
                    await IssueSerialsAsync(tenantId, request.WarehouseId, movement.Id, movementLine, line, nowUtc, ct);
                }

                return;

            default:
                throw new DomainException("product_tracking_invalid", "Modo de trazabilidad no soportado.");
        }
    }

    private async Task ReceiveLotsAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid movementId,
        InventoryMovementLineEntity movementLine,
        InventoryMovementLine line,
        decimal unitCost,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (line.Lots is not { Count: > 0 })
        {
            throw new DomainException("inventory_lot_required",
                "Debe indicar el lote y su fecha de vencimiento al recibir este artículo.");
        }

        var normalizedLots = NormalizeRequestedLots(line.Lots, line.Quantity);
        DetachTrackedLots(line.ProductId, warehouseId);
        foreach (var lotReq in normalizedLots.OrderBy(lot => lot.Code, StringComparer.Ordinal))
        {
            var lockKey = $"{tenantId:D}|lot|{line.ProductId:D}|{lotReq.Code}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);

            var knownExpiration = await db.StockLotBalances.AsNoTracking()
                .Where(l => l.ProductId == line.ProductId && l.LotCode == lotReq.Code)
                .Select(l => (DateOnly?)l.ExpirationDate)
                .FirstOrDefaultAsync(ct);

            DateOnly expirationDate;
            if (lotReq.ExpirationDate is { } exp && exp != default)
            {
                if (knownExpiration is { } existingExp && existingExp != exp)
                {
                    throw new DomainException("inventory_lot_expiration_mismatch",
                        $"El lote '{lotReq.Code}' ya fue registrado con vencimiento {existingExp:yyyy-MM-dd}.");
                }

                expirationDate = exp;
            }
            else if (knownExpiration is { } existingExp)
            {
                expirationDate = existingExp;
            }
            else
            {
                throw new DomainException("inventory_lot_expiration_required",
                    $"Indique la fecha de vencimiento para el lote '{lotReq.Code}'.");
            }

            var seed = StockLotBalance.Create(Guid.CreateVersion7(), tenantId, warehouseId, line.ProductId, lotReq.Code, expirationDate, nowUtc);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO inventory.stock_lot_balances
                    (id, tenant_id, warehouse_id, product_id, lot_code, expiration_date, quantity_on_hand, receipt_unit_cost, created_at_utc)
                VALUES ({seed.Id}, {tenantId}, {warehouseId}, {line.ProductId}, {seed.LotCode}, {expirationDate}, 0, 0, {nowUtc})
                ON CONFLICT (tenant_id, warehouse_id, product_id, lot_code) DO NOTHING
                """, ct);

            var lockedLot = (await db.StockLotBalances
                .FromSql($"""
                    SELECT * FROM inventory.stock_lot_balances
                    WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId} AND product_id = {line.ProductId} AND lot_code = {seed.LotCode}
                    FOR UPDATE
                    """)
                .ToListAsync(ct)).Single();

            lockedLot.EnsureSameExpiration(expirationDate);
            lockedLot.Receive(lotReq.Quantity, unitCost, nowUtc);
            movementLine.AddLotDetail(InventoryMovementLotDetail.Create(
                tenantId, movementId, movementLine.Id, line.ProductId, lockedLot, lotReq.Quantity));
        }
    }

    private async Task IssueLotsAsync(
        Guid tenantId,
        Guid warehouseId,
        DateOnly movementDate,
        Guid movementId,
        InventoryMovementLineEntity movementLine,
        InventoryMovementLine line,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        DetachTrackedLots(line.ProductId, warehouseId);
        var warehouseLots = await db.StockLotBalances
            .FromSql($"""
                SELECT * FROM inventory.stock_lot_balances
                WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId} AND product_id = {line.ProductId}
                ORDER BY expiration_date ASC, lot_code ASC, id ASC
                FOR UPDATE
                """)
            .ToListAsync(ct);

        if (line.Lots is { Count: > 0 })
        {
            var requestedLots = NormalizeRequestedLots(line.Lots, line.Quantity);
            var byCode = warehouseLots.ToDictionary(l => l.LotCode, StringComparer.Ordinal);
            foreach (var req in requestedLots)
            {
                if (!byCode.TryGetValue(req.Code, out var lotBalance))
                {
                    throw new DomainException("inventory_lot_not_available",
                        $"El lote '{req.Code}' no tiene existencias en la bodega seleccionada.");
                }

                if (req.ExpirationDate is { } exp && exp != lotBalance.ExpirationDate)
                {
                    throw new DomainException("inventory_lot_expiration_mismatch",
                        $"La fecha de vencimiento indicada para el lote '{req.Code}' no coincide con la registrada ({lotBalance.ExpirationDate:yyyy-MM-dd}).");
                }

                lotBalance.Issue(req.Quantity, movementDate, nowUtc);
                movementLine.AddLotDetail(InventoryMovementLotDetail.Create(
                    tenantId, movementId, movementLine.Id, line.ProductId, lotBalance, req.Quantity));
            }

            return;
        }

        // Asignación automática FEFO: lotes con existencia vigentes a la fecha de operación, del más próximo a vencer al más lejano.
        var withStock = warehouseLots.Where(l => l.QuantityOnHand > 0m).ToList();
        var validLots = withStock.Where(l => l.ExpirationDate >= movementDate).ToList();
        var totalValid = validLots.Sum(l => l.QuantityOnHand);
        if (totalValid < line.Quantity)
        {
            if (withStock.Any(l => l.ExpirationDate < movementDate))
            {
                throw new DomainException("inventory_lot_expired",
                    "No hay saldo vigente suficiente; existen unidades en lotes vencidos bloqueadas para la venta.");
            }

            throw new DomainException("inventory_lot_insufficient_stock",
                $"No hay saldo suficiente por lote en la bodega: disponible {totalValid:0.####}, solicitado {line.Quantity:0.####}.");
        }

        var remaining = line.Quantity;
        foreach (var lotBalance in validLots)
        {
            if (remaining <= 0m)
            {
                break;
            }

            var allocated = Math.Min(remaining, lotBalance.QuantityOnHand);
            lotBalance.Issue(allocated, movementDate, nowUtc);
            movementLine.AddLotDetail(InventoryMovementLotDetail.Create(
                tenantId, movementId, movementLine.Id, line.ProductId, lotBalance, allocated));
            remaining -= allocated;
        }
    }

    private async Task ReceiveSerialsAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid movementId,
        InventoryMovementLineEntity movementLine,
        InventoryMovementLine line,
        decimal unitCost,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var expectedCount = (int)line.Quantity;
        if (line.SerialNumbers is null || line.SerialNumbers.Count != expectedCount)
        {
            throw new DomainException("inventory_serial_count_mismatch",
                $"Se requieren exactamente {expectedCount} números de serie para esta recepción.");
        }

        var normalized = line.SerialNumbers.Select(ProductSerial.Normalize).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        if (normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length)
        {
            throw new ConflictException("inventory_serial_duplicated",
                "Hay números de serie repetidos dentro de la misma recepción.");
        }

        foreach (var sn in normalized)
        {
            var lockKey = $"{tenantId:D}|serial|{line.ProductId:D}|{sn}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        }

        var alreadyRegistered = await db.ProductSerials.AsNoTracking()
            .Where(s => s.ProductId == line.ProductId && normalized.Contains(s.SerialNumber))
            .Select(s => s.SerialNumber)
            .FirstOrDefaultAsync(ct);
        if (alreadyRegistered is not null)
        {
            throw new ConflictException("inventory_serial_duplicated",
                $"El número de serie '{alreadyRegistered}' ya existe para este artículo.");
        }

        foreach (var sn in normalized)
        {
            var serial = ProductSerial.Create(Guid.CreateVersion7(), tenantId, line.ProductId, warehouseId, sn, unitCost, nowUtc);
            db.ProductSerials.Add(serial);
            movementLine.AddSerialDetail(InventoryMovementSerialDetail.Create(
                tenantId, movementId, movementLine.Id, line.ProductId, serial));
        }
    }

    private async Task IssueSerialsAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid movementId,
        InventoryMovementLineEntity movementLine,
        InventoryMovementLine line,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var expectedCount = (int)line.Quantity;
        if (line.SerialNumbers is null || line.SerialNumbers.Count != expectedCount)
        {
            throw new DomainException("inventory_serial_selection_required",
                $"Seleccione exactamente {expectedCount} números de serie disponibles para la venta.");
        }

        var normalized = line.SerialNumbers.Select(ProductSerial.Normalize).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        if (normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length)
        {
            throw new DomainException("inventory_serial_duplicated_selection",
                "No puede seleccionar el mismo número de serie más de una vez.");
        }

        DetachTrackedSerials(line.ProductId);
        var lockedSerials = await db.ProductSerials
            .FromSql($"""
                SELECT * FROM inventory.product_serials
                WHERE tenant_id = {tenantId} AND product_id = {line.ProductId} AND serial_number = ANY({normalized})
                ORDER BY serial_number ASC
                FOR UPDATE
                """)
            .ToDictionaryAsync(s => s.SerialNumber, StringComparer.Ordinal, ct);

        foreach (var sn in normalized)
        {
            if (!lockedSerials.TryGetValue(sn, out var serial))
            {
                throw new DomainException("inventory_serial_not_available",
                    $"El número de serie '{sn}' no está registrado para este artículo.");
            }

            serial.Issue(warehouseId, nowUtc);
            movementLine.AddSerialDetail(InventoryMovementSerialDetail.Create(
                tenantId, movementId, movementLine.Id, line.ProductId, serial));
        }
    }

    private async Task ApplyReturnTraceabilityAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid correctionMovementId,
        InventoryReturnLine requested,
        InventoryMovementLineEntity originLine,
        InventoryMovementLineEntity correctionLine,
        InventoryTrackingMode mode,
        IReadOnlyList<InventoryMovementLineEntity> previousReturnLines,
        bool isEntry,
        bool returnAll,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        switch (mode)
        {
            case InventoryTrackingMode.None:
                if (requested.Lots is { Count: > 0 } || requested.SerialNumbers is { Count: > 0 })
                {
                    throw new DomainException("inventory_tracking_not_enabled",
                        "El artículo no lleva trazabilidad por lote ni por serie.");
                }

                return;

            case InventoryTrackingMode.Lot:
                if (requested.SerialNumbers is { Count: > 0 })
                {
                    throw new DomainException("inventory_serial_not_enabled",
                        "El artículo controla lotes, no números de serie.");
                }

                await ReturnLotsAsync(
                    tenantId, warehouseId, correctionMovementId, requested, originLine, correctionLine,
                    previousReturnLines, isEntry, returnAll, nowUtc, ct);
                return;

            case InventoryTrackingMode.Serial:
                if (requested.Lots is { Count: > 0 })
                {
                    throw new DomainException("inventory_lot_not_enabled",
                        "El artículo controla números de serie, no lotes.");
                }

                EnsureWholeSerialQuantity(requested.Quantity);
                await ReturnSerialsAsync(
                    tenantId, warehouseId, correctionMovementId, requested, originLine, correctionLine,
                    previousReturnLines, isEntry, returnAll, nowUtc, ct);
                return;
        }
    }

    private async Task ReturnLotsAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid correctionMovementId,
        InventoryReturnLine requested,
        InventoryMovementLineEntity originLine,
        InventoryMovementLineEntity correctionLine,
        IReadOnlyList<InventoryMovementLineEntity> previousReturnLines,
        bool isEntry,
        bool returnAll,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var originLots = originLine.Lots
            .GroupBy(l => l.LotCode, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (First: g.First(), Quantity: g.Sum(x => x.Quantity)),
                StringComparer.Ordinal);
        if (originLots.Count == 0)
        {
            return;
        }

        var alreadyReturnedByLot = previousReturnLines
            .SelectMany(l => l.Lots)
            .GroupBy(l => l.LotCode, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity), StringComparer.Ordinal);

        List<(string Code, decimal Quantity)> allocations;
        if (returnAll)
        {
            allocations = originLots
                .Select(kv => (kv.Key, Pending: kv.Value.Quantity - alreadyReturnedByLot.GetValueOrDefault(kv.Key)))
                .Where(x => x.Pending > 0m)
                .OrderBy(x => x.Key, StringComparer.Ordinal)
                .ToList();
        }
        else if (requested.Lots is { Count: > 0 })
        {
            var normalized = NormalizeRequestedLots(requested.Lots, requested.Quantity);
            allocations = [];
            foreach (var req in normalized)
            {
                if (!originLots.TryGetValue(req.Code, out var originLot))
                {
                    throw new DomainException("inventory_return_lot_unavailable",
                        $"El lote '{req.Code}' no pertenece al movimiento original.");
                }

                var pending = originLot.Quantity - alreadyReturnedByLot.GetValueOrDefault(req.Code);
                if (req.Quantity > pending)
                {
                    throw new DomainException("inventory_return_quantity_exceeded",
                        $"La cantidad a devolver del lote '{req.Code}' supera el saldo pendiente ({pending:0.####}).");
                }

                allocations.Add((req.Code, req.Quantity));
            }
        }
        else
        {
            var orderedCandidates = isEntry
                ? originLots.Values.OrderByDescending(x => x.First.ExpirationDate).ThenBy(x => x.First.LotCode, StringComparer.Ordinal)
                : originLots.Values.OrderBy(x => x.First.ExpirationDate).ThenBy(x => x.First.LotCode, StringComparer.Ordinal);

            allocations = [];
            var remaining = requested.Quantity;
            foreach (var candidate in orderedCandidates)
            {
                if (remaining <= 0m)
                {
                    break;
                }

                var pending = candidate.Quantity - alreadyReturnedByLot.GetValueOrDefault(candidate.First.LotCode);
                if (pending <= 0m)
                {
                    continue;
                }

                var take = Math.Min(remaining, pending);
                allocations.Add((candidate.First.LotCode, take));
                remaining -= take;
            }

            if (remaining > 0m)
            {
                throw new DomainException("inventory_return_quantity_exceeded", "La cantidad supera lo pendiente por devolver en los lotes originales.");
            }
        }

        var lotCodes = allocations.Select(a => a.Code).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        DetachTrackedLots(originLine.ProductId, warehouseId);
        var lockedLots = await db.StockLotBalances
            .FromSql($"""
                SELECT * FROM inventory.stock_lot_balances
                WHERE tenant_id = {tenantId} AND warehouse_id = {warehouseId} AND product_id = {originLine.ProductId} AND lot_code = ANY({lotCodes})
                ORDER BY lot_code ASC
                FOR UPDATE
                """)
            .ToDictionaryAsync(l => l.LotCode, StringComparer.Ordinal, ct);

        foreach (var (code, qty) in allocations)
        {
            if (!lockedLots.TryGetValue(code, out var lotBalance))
            {
                throw new DomainException("inventory_lot_not_available", $"No se encontró el saldo del lote '{code}' en la bodega.");
            }

            var historicalReceiptCost = originLots[code].First.ReceiptUnitCost;
            if (isEntry)
            {
                lotBalance.RestoreFromSaleReturn(qty, historicalReceiptCost, nowUtc);
            }
            else
            {
                lotBalance.DeductPurchaseReturn(qty, nowUtc);
            }

            correctionLine.AddLotDetail(InventoryMovementLotDetail.Create(
                tenantId, correctionMovementId, correctionLine.Id, originLine.ProductId, lotBalance, qty));
        }
    }

    private async Task ReturnSerialsAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid correctionMovementId,
        InventoryReturnLine requested,
        InventoryMovementLineEntity originLine,
        InventoryMovementLineEntity correctionLine,
        IReadOnlyList<InventoryMovementLineEntity> previousReturnLines,
        bool isEntry,
        bool returnAll,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var originSerials = originLine.Serials.Select(s => s.SerialNumber).ToHashSet(StringComparer.Ordinal);
        if (originSerials.Count == 0)
        {
            return;
        }

        var returnedSerials = previousReturnLines
            .SelectMany(l => l.Serials)
            .Select(s => s.SerialNumber)
            .ToHashSet(StringComparer.Ordinal);
        var pendingSerials = originSerials.Where(s => !returnedSerials.Contains(s))
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();

        var expectedCount = (int)requested.Quantity;
        string[] targetSerials;
        if (returnAll)
        {
            targetSerials = pendingSerials;
        }
        else if (requested.SerialNumbers is { Count: > 0 })
        {
            if (requested.SerialNumbers.Count != expectedCount)
            {
                throw new DomainException("inventory_serial_count_mismatch",
                    $"Indique exactamente {expectedCount} números de serie a devolver.");
            }

            targetSerials = requested.SerialNumbers.Select(ProductSerial.Normalize).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            if (targetSerials.Distinct(StringComparer.Ordinal).Count() != targetSerials.Length)
            {
                throw new DomainException("inventory_serial_duplicated_selection",
                    "No puede repetir números de serie en la misma devolución.");
            }

            foreach (var sn in targetSerials)
            {
                if (!originSerials.Contains(sn))
                {
                    throw new DomainException("inventory_return_serial_unavailable",
                        $"El número de serie '{sn}' no pertenece al documento original.");
                }

                if (returnedSerials.Contains(sn))
                {
                    throw new DomainException("inventory_return_serial_already_returned",
                        $"El número de serie '{sn}' ya fue devuelto anteriormente.");
                }
            }
        }
        else if (pendingSerials.Length == expectedCount)
        {
            targetSerials = pendingSerials;
        }
        else
        {
            throw new DomainException("inventory_return_serial_required",
                "Indique los números de serie originales que desea devolver.");
        }

        DetachTrackedSerials(originLine.ProductId);
        var lockedSerials = await db.ProductSerials
            .FromSql($"""
                SELECT * FROM inventory.product_serials
                WHERE tenant_id = {tenantId} AND product_id = {originLine.ProductId} AND serial_number = ANY({targetSerials})
                ORDER BY serial_number ASC
                FOR UPDATE
                """)
            .ToDictionaryAsync(s => s.SerialNumber, StringComparer.Ordinal, ct);

        foreach (var sn in targetSerials)
        {
            if (!lockedSerials.TryGetValue(sn, out var serial))
            {
                throw new DomainException("inventory_serial_not_available", $"El número de serie '{sn}' no existe.");
            }

            if (isEntry)
            {
                serial.RestoreFromSaleReturn(warehouseId, nowUtc);
            }
            else
            {
                serial.ReturnToSupplier(warehouseId, nowUtc);
            }

            correctionLine.AddSerialDetail(InventoryMovementSerialDetail.Create(
                tenantId, correctionMovementId, correctionLine.Id, originLine.ProductId, serial));
        }
    }

    private static List<(string Code, decimal Quantity, DateOnly? ExpirationDate)> NormalizeRequestedLots(
        IReadOnlyList<InventoryLotAllocation> lots,
        decimal expectedLineQuantity)
    {
        var result = new List<(string Code, decimal Quantity, DateOnly? ExpirationDate)>(lots.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        decimal total = 0m;
        foreach (var lot in lots)
        {
            if (lot is null)
            {
                throw new DomainException("inventory_lot_code_invalid", "La asignación de lote no es válida.");
            }

            var code = StockLotBalance.NormalizeCode(lot.LotCode);
            if (!seen.Add(code))
            {
                throw new DomainException("inventory_duplicate_lot", $"El lote '{code}' está repetido en la misma línea.");
            }

            if (!StockBalance.IsValidQuantity(lot.Quantity))
            {
                throw new DomainException("inventory_quantity_invalid",
                    "La cantidad asignada a cada lote debe ser mayor que cero y tener hasta cuatro decimales.");
            }

            total += lot.Quantity;
            result.Add((code, lot.Quantity, lot.ExpirationDate));
        }

        if (total != expectedLineQuantity)
        {
            throw new DomainException("inventory_lot_quantity_mismatch",
                $"La suma de cantidades por lote ({total:0.####}) debe coincidir con la cantidad de la línea ({expectedLineQuantity:0.####}).");
        }

        return result;
    }

    private static void EnsureWholeSerialQuantity(decimal quantity)
    {
        if (quantity < 1m || quantity > int.MaxValue || decimal.Truncate(quantity) != quantity)
        {
            throw new DomainException("inventory_serial_quantity_invalid",
                "Los artículos con control por número de serie requieren cantidades enteras positivas.");
        }
    }

    private void DetachTrackedLots(Guid productId, Guid warehouseId)
    {
        foreach (var entry in db.ChangeTracker.Entries<StockLotBalance>()
            .Where(e => e.Entity.ProductId == productId && e.Entity.WarehouseId == warehouseId)
            .ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private void DetachTrackedSerials(Guid productId)
    {
        foreach (var entry in db.ChangeTracker.Entries<ProductSerial>()
            .Where(e => e.Entity.ProductId == productId)
            .ToList())
        {
            entry.State = EntityState.Detached;
        }
    }
}
