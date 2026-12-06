using ERP.BuildingBlocks.Domain;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;

namespace ERP.Modules.Inventory.Services;

public sealed class StockAdjustmentService(InventoryDbContext db, SharedTenantTransactionContext sharedTransaction,
    InventoryStockService stock, IAccountingPostingService accounting)
{
    public Task<StockAdjustmentResponse> RegisterAsync(StockAdjustmentRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 300)
        {
            throw new DomainException("inventory_adjustment_reason_required", "Indique un motivo de 1 a 300 caracteres para el ajuste.");
        }

        if (string.IsNullOrWhiteSpace(request.OffsetAccountCode))
        {
            throw new DomainException("inventory_adjustment_offset_required", "Indique el código de la cuenta de contrapartida.");
        }

        var movementRequest = new InventoryMovementRequest($"inventory:adjustment:{request.AdjustmentId:D}",
            "inventory", "adjustment", request.AdjustmentId, request.WarehouseId, request.Kind, request.Date,
            [new InventoryMovementLine(request.ProductId, request.Quantity, request.UnitCost, request.Lots, request.SerialNumbers)]);

        return db.InSharedTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var movement = await stock.RegisterAdjustmentAsync(movementRequest, ct);
            if (movement.TotalCost <= 0m)
            {
                throw new DomainException("inventory_adjustment_zero_cost", "El ajuste debe tener un valor positivo para contabilizarse.");
            }

            var journal = await accounting.PostInventoryAdjustmentAsync(request.AdjustmentId, request.Date, request.Reason,
                request.OffsetAccountCode, movement.TotalCost, request.Kind == InventoryMovementKind.Entrada, ct);
            return new StockAdjustmentResponse(movement.MovementId, journal.JournalEntryId, movement.TotalCost, movement.AlreadyProcessed);
        }, cancellationToken);
    }
}
