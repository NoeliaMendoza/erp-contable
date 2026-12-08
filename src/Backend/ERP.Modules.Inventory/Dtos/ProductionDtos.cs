using System.Text.Json.Serialization;
using ERP.Modules.Accounting.Contracts;

namespace ERP.Modules.Inventory.Dtos;

public sealed record ProductionComponentInput([property: JsonRequired] Guid ProductId, [property: JsonRequired] decimal Quantity);
public sealed record SaveProductionRecipeRequest(
    [property: JsonRequired] Guid Id, [property: JsonRequired] string Code, [property: JsonRequired] string Name,
    [property: JsonRequired] Guid ProductId, [property: JsonRequired] decimal Yield,
    [property: JsonRequired] decimal WastePercent, [property: JsonRequired] decimal IndirectCost,
    [property: JsonRequired] ProductionAccounts Accounts, [property: JsonRequired] IReadOnlyList<ProductionComponentInput> Components);
public sealed record ProductionStatusRequest(bool? IsActive);
public sealed record CreateProductionOrderRequest([property: JsonRequired] Guid Id, [property: JsonRequired] Guid RecipeId,
    [property: JsonRequired] Guid WarehouseId, [property: JsonRequired] DateOnly Date, [property: JsonRequired] decimal Quantity);
public sealed record CompleteProductionOrderRequest([property: JsonRequired] Guid OperationId, [property: JsonRequired] DateOnly Date,
    [property: JsonRequired] decimal Quantity, [property: JsonRequired] decimal OverheadCost,
    [property: JsonRequired] IReadOnlyList<ProductionComponentInput> Materials);
public sealed record CancelProductionOrderRequest([property: JsonRequired] Guid OperationId, [property: JsonRequired] DateOnly Date,
    [property: JsonRequired] string Reason);

public sealed record ProductionProductOption(Guid Id, string Code, string Name, string Unit);
public sealed record ProductionWarehouseOption(Guid Id, string Code, string Name, bool IsDefault);
public sealed record ProductionOptionsResponse(IReadOnlyList<ProductionProductOption> Products, IReadOnlyList<ProductionWarehouseOption> Warehouses,
    IReadOnlyList<ProductionAccountOption> Accounts);
public sealed record ProductionRecipeMaterialResponse(Guid ProductId, string Code, string Name, string Unit, decimal Quantity);
public sealed record ProductionRecipeResponse(Guid Id, Guid FamilyId, Guid? PreviousVersionId, string Code, string Name, int Version,
    bool IsActive, Guid ProductId, string ProductCode, string ProductName, string Unit, decimal Yield, decimal WastePercent,
    decimal IndirectCost, ProductionAccounts Accounts, IReadOnlyList<ProductionRecipeMaterialResponse> Components,
    DateTimeOffset CreatedAtUtc, Guid? CreatedBy, DateTimeOffset? StatusChangedAtUtc, Guid? StatusChangedBy, bool AlreadyProcessed = false);
public sealed record ProductionMaterialResponse(Guid ProductId, string Code, string Name, string Unit,
    decimal ExpectedQuantity, decimal ExpectedUnitCost, decimal ExpectedCost, decimal? Available, decimal? Missing,
    decimal? ActualQuantity, decimal? ActualUnitCost, decimal? ActualCost, decimal? QuantityVariance, decimal? ActualLossQuantity);
public sealed record ProductionOrderSummary(Guid Id, Guid RecipeId, string RecipeCode, int RecipeVersion, Guid ProductId,
    string ProductCode, string ProductName, Guid WarehouseId, string WarehouseName, DateOnly Date, string Status,
    decimal PlannedQuantity, decimal ExpectedCost, decimal? ActualQuantity, decimal? TotalCost, DateTimeOffset CreatedAtUtc);
public sealed record ProductionOrderResponse(ProductionOrderSummary Order, IReadOnlyList<ProductionMaterialResponse> Materials,
    decimal ExpectedOverheadCost, decimal? OverheadCost, decimal? MaterialCost, decimal? UnitCost, decimal? CostVariance,
    decimal? OutputVariance, DateOnly? CompletionDate, Guid? ConsumptionMovementId, Guid? ReceiptMovementId, Guid? JournalEntryId,
    DateTimeOffset? CompletedAtUtc, Guid? CompletedBy, DateOnly? CancellationDate, string? CancellationReason,
    Guid? ConsumptionReturnId, Guid? ReceiptReturnId, Guid? ReversalJournalEntryId, DateTimeOffset? CancelledAtUtc,
    Guid? CancelledBy, Guid? CreatedBy, bool AlreadyProcessed = false);
