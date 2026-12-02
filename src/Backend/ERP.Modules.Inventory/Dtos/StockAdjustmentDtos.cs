using ERP.Modules.Inventory.Contracts;

namespace ERP.Modules.Inventory.Dtos;

public sealed record StockAdjustmentRequest(Guid AdjustmentId, Guid WarehouseId, Guid ProductId,
    InventoryMovementKind Kind, DateOnly Date, decimal Quantity, decimal? UnitCost, string? Reason, string? OffsetAccountCode);

public sealed record StockAdjustmentResponse(Guid MovementId, Guid JournalEntryId, decimal TotalCost, bool AlreadyProcessed);
