using System.Text.Json.Serialization;

namespace ERP.Modules.Inventory.Dtos;

public sealed record RegisterPhysicalCountRequest(
    [property: JsonRequired] Guid CountId,
    [property: JsonRequired] Guid WarehouseId,
    [property: JsonRequired] Guid ProductId,
    [property: JsonRequired] decimal Counted);

public sealed record ApplyPhysicalCountRequest(DateOnly? Date, string? OffsetAccountCode, decimal? UnitCost);

public sealed record PhysicalCountResponse(
    Guid Id,
    Guid WarehouseId,
    Guid ProductId,
    string ProductSku,
    string ProductName,
    string UnitCode,
    decimal Recorded,
    decimal Counted,
    decimal Difference,
    decimal UnitCost,
    decimal? AdjustmentCost,
    DateTimeOffset CreatedAt,
    Guid? CreatedBy,
    DateTimeOffset? AppliedAt,
    Guid? AppliedBy,
    Guid? AdjustmentId,
    Guid? MovementId,
    Guid? JournalEntryId,
    decimal? AppliedUnitCost);
