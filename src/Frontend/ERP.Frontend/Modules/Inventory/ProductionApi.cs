using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Inventory;

public sealed record ProductionOption(Guid Id, string Code, string Name, string Unit = "");
public sealed record ProductionRecipeOption(Guid Id, string Code, string Name, int Version, bool IsActive, Guid ProductId, string ProductName, decimal Yield);
public sealed record ProductionWarehouse(Guid Id, string Code, string Name, bool IsDefault);
public sealed record ProductionOptions(IReadOnlyList<ProductionOption> Products, IReadOnlyList<ProductionWarehouse> Warehouses,
    IReadOnlyList<ProductionAccountOption> Accounts);
public sealed record ProductionAccountOption(string Code, string Name, string Kind);
public sealed record ProductionMaterial(Guid ProductId, string Code, string Name, string Unit,
    decimal ExpectedQuantity, decimal ExpectedUnitCost, decimal ExpectedCost, decimal? Available, decimal? Missing,
    decimal? ActualQuantity, decimal? ActualUnitCost, decimal? ActualCost, decimal? QuantityVariance, decimal? ActualLossQuantity);
public sealed record ProductionOrderSummary(Guid Id, Guid RecipeId, string RecipeCode, int RecipeVersion, Guid ProductId,
    string ProductCode, string ProductName, Guid WarehouseId, string WarehouseName, DateOnly Date, string Status,
    decimal PlannedQuantity, decimal ExpectedCost, decimal? ActualQuantity, decimal? TotalCost, DateTimeOffset CreatedAtUtc)
{
    private static readonly System.Globalization.CultureInfo Ecuador = System.Globalization.CultureInfo.GetCultureInfo("es-EC");

    /// <summary>Estado en español para la pantalla.</summary>
    public string StatusLabel => Status switch
    {
        "Draft" => "Borrador",
        "Completed" => "Cerrada",
        "Cancelled" => "Cancelada",
        _ => Status,
    };

    /// <summary>Resumen de la orden en una línea: receta, bodega, fecha, cantidad y costo.</summary>
    public string DetailLabel =>
        $"Receta {RecipeCode}, {WarehouseName}, {Date.ToString("dd/MM/yyyy", Ecuador)}. Cantidad {PlannedQuantity.ToString("N2", Ecuador)}, costo estimado USD {ExpectedCost.ToString("N2", Ecuador)}";
}
public sealed record ProductionOrder(ProductionOrderSummary Order, IReadOnlyList<ProductionMaterial> Materials,
    decimal ExpectedOverheadCost, decimal? OverheadCost, decimal? MaterialCost, decimal? UnitCost, decimal? CostVariance,
    decimal? OutputVariance, DateOnly? CompletionDate, Guid? ConsumptionMovementId, Guid? ReceiptMovementId, Guid? JournalEntryId,
    DateTimeOffset? CompletedAtUtc, Guid? CompletedBy, DateOnly? CancellationDate, string? CancellationReason,
    Guid? ConsumptionReturnId, Guid? ReceiptReturnId, Guid? ReversalJournalEntryId, DateTimeOffset? CancelledAtUtc,
    Guid? CancelledBy, Guid? CreatedBy, bool AlreadyProcessed = false);
public sealed record ProductionOrderRequest(Guid Id, Guid RecipeId, Guid WarehouseId, DateOnly Date, decimal Quantity);
public sealed record ProductionComponentRequest(Guid ProductId, decimal Quantity);
public sealed record CompleteProductionRequest(Guid OperationId, DateOnly Date, decimal Quantity, decimal OverheadCost,
    IReadOnlyList<ProductionComponentRequest> Materials);
public sealed record CancelProductionRequest(Guid OperationId, DateOnly Date, string Reason);

public sealed class ProductionApi(ErpApiClient api)
{
    public Task<ProductionOptions> OptionsAsync() => api.GetAsync<ProductionOptions>("api/v1/production/options");
    public Task<PagedResult<ProductionRecipeOption>> RecipesAsync() => api.GetAsync<PagedResult<ProductionRecipeOption>>("api/v1/production/recipes?page=1&pageSize=100&isActive=true");
    public Task<PagedResult<ProductionOrderSummary>> OrdersAsync(int page = 1) => api.GetAsync<PagedResult<ProductionOrderSummary>>($"api/v1/production/orders?page={page}&pageSize=50");
    public Task<ProductionOrder> OrderAsync(Guid id) => api.GetAsync<ProductionOrder>($"api/v1/production/orders/{id}");
    public Task<ProductionOrder> CreateAsync(ProductionOrderRequest request) => api.SendJsonAsync<ProductionOrder>(HttpMethod.Post, "api/v1/production/orders", request);
    public Task<ProductionOrder> CompleteAsync(Guid id, CompleteProductionRequest request) => api.SendJsonAsync<ProductionOrder>(HttpMethod.Post, $"api/v1/production/orders/{id}/complete", request);
    public Task<ProductionOrder> CancelAsync(Guid id, CancelProductionRequest request) => api.SendJsonAsync<ProductionOrder>(HttpMethod.Post, $"api/v1/production/orders/{id}/cancel", request);
}
