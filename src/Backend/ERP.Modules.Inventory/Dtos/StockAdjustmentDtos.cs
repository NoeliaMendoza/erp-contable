using System.Text.Json.Serialization;
using ERP.Modules.Inventory.Contracts;

namespace ERP.Modules.Inventory.Dtos;

public sealed record StockAdjustmentRequest(
    [property: JsonRequired] Guid AdjustmentId,
    [property: JsonRequired] Guid WarehouseId,
    [property: JsonRequired] Guid ProductId,
    [property: JsonRequired] InventoryMovementKind Kind,
    [property: JsonRequired] DateOnly Date,
    [property: JsonRequired] decimal Quantity,
    decimal? UnitCost,
    string? Reason,
    string? OffsetAccountCode,
    IReadOnlyList<InventoryLotAllocation>? Lots = null,
    IReadOnlyList<string>? SerialNumbers = null);

public sealed record StockAdjustmentResponse(Guid MovementId, Guid JournalEntryId, decimal TotalCost, bool AlreadyProcessed);
