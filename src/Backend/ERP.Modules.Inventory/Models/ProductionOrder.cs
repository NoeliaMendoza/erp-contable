using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Inventory.Models;

public enum ProductionOrderStatus { Draft, Completed, Cancelled }

public sealed class ProductionOrder : ITenantOwned
{
    private readonly List<ProductionOrderMaterial> _materials = [];
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid RecipeId { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public DateOnly Date { get; private set; }
    public decimal PlannedQuantity { get; private set; }
    public decimal ExpectedOverheadCost { get; private set; }
    public ProductionOrderStatus Status { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateOnly? CompletionDate { get; private set; }
    public decimal? ActualQuantity { get; private set; }
    public decimal? MaterialCost { get; private set; }
    public decimal? OverheadCost { get; private set; }
    public decimal? TotalCost { get; private set; }
    public decimal? UnitCost { get; private set; }
    public Guid? ConsumptionMovementId { get; private set; }
    public Guid? ReceiptMovementId { get; private set; }
    public Guid? JournalEntryId { get; private set; }
    public string? CompletionFingerprint { get; private set; }
    public DateTimeOffset? CompletedAtUtc { get; private set; }
    public Guid? CompletedBy { get; private set; }
    public DateOnly? CancellationDate { get; private set; }
    public string? CancellationReason { get; private set; }
    public string? CancellationFingerprint { get; private set; }
    public Guid? ConsumptionReturnId { get; private set; }
    public Guid? ReceiptReturnId { get; private set; }
    public Guid? ReversalJournalEntryId { get; private set; }
    public DateTimeOffset? CancelledAtUtc { get; private set; }
    public Guid? CancelledBy { get; private set; }
    public IReadOnlyList<ProductionOrderMaterial> Materials => _materials;

    public static ProductionOrder Create(Guid id, ProductionRecipe recipe, Guid warehouseId, DateOnly date,
        decimal quantity, IReadOnlyDictionary<Guid, decimal> costs, DateTimeOffset now, Guid? actor)
    {
        if (id == Guid.Empty || warehouseId == Guid.Empty) { throw new DomainException("production_order_invalid", "Indique el identificador de orden y la bodega."); }
        ProductionRules.Date(date);
        ProductionRules.Quantity(quantity);
        var order = new ProductionOrder
        {
            Id = id,
            TenantId = recipe.TenantId,
            RecipeId = recipe.Id,
            ProductId = recipe.ProductId,
            WarehouseId = warehouseId,
            Date = date,
            PlannedQuantity = quantity,
            CreatedAtUtc = now,
            CreatedBy = actor,
            ExpectedOverheadCost = ProductionRules.ScaledOverhead(recipe.IndirectCost, quantity, recipe.Yield),
        };
        foreach (var component in recipe.Components)
        {
            var expected = ProductionRules.Expected(component.Quantity, quantity, recipe.Yield, recipe.WastePercent);
            order._materials.Add(new ProductionOrderMaterial(recipe.TenantId, id, component.ProductId, expected, costs.GetValueOrDefault(component.ProductId)));
        }
        ProductionRules.Money(order.Materials.Sum(m => m.ExpectedCost) + order.ExpectedOverheadCost);
        return order;
    }

    public void Complete(DateOnly date, decimal quantity, decimal overhead, Guid consumptionId, Guid receiptId, Guid journalId,
        IReadOnlyDictionary<Guid, (decimal Quantity, decimal UnitCost, decimal Cost)> actuals,
        string fingerprint, DateTimeOffset now, Guid? actor)
    {
        RequireDraft();
        if (date < Date || actuals.Count != _materials.Count || _materials.Any(m => !actuals.ContainsKey(m.ProductId))
            || consumptionId == Guid.Empty || receiptId == Guid.Empty || journalId == Guid.Empty || string.IsNullOrWhiteSpace(fingerprint) || fingerprint.Length > 64)
        { throw new DomainException("production_completion_invalid", "Revise fecha, consumos e identificadores de la orden."); }
        ProductionRules.Date(date); ProductionRules.Quantity(quantity); ProductionRules.Money(overhead);
        foreach (var actual in actuals.Values)
        {
            ProductionRules.Quantity(actual.Quantity, true); ProductionRules.Money(actual.Cost);
            if (!StockBalance.IsValidUnitCost(actual.UnitCost) || StockBalance.RoundAmount(actual.Quantity * actual.UnitCost) != actual.Cost)
            { throw new DomainException("production_cost_invalid", "El costo del consumo no coincide con su cantidad y costo unitario."); }
        }
        var total = ProductionRules.Money(actuals.Values.Sum(a => a.Cost) + overhead);
        if (total <= 0m) { throw new DomainException("production_cost_invalid", "El costo total debe ser positivo."); }
        CompletionDate = date; ActualQuantity = ProductionRules.Quantity(quantity); OverheadCost = ProductionRules.Money(overhead);
        foreach (var material in _materials)
        {
            var actual = actuals[material.ProductId];
            material.Complete(actual.Quantity, actual.UnitCost, actual.Cost);
        }
        MaterialCost = ProductionRules.Money(actuals.Values.Sum(a => a.Cost));
        TotalCost = total;
        UnitCost = decimal.Round(TotalCost.Value / quantity, 4, MidpointRounding.AwayFromZero);
        ConsumptionMovementId = consumptionId; ReceiptMovementId = receiptId; JournalEntryId = journalId;
        CompletionFingerprint = fingerprint; CompletedAtUtc = now; CompletedBy = actor; Status = ProductionOrderStatus.Completed;
    }

    public void Cancel(DateOnly date, string reason, string fingerprint, Guid consumptionReturn, Guid receiptReturn,
        Guid reversalId, DateTimeOffset now, Guid? actor)
    {
        if (Status != ProductionOrderStatus.Completed || date < CompletionDate || consumptionReturn == Guid.Empty
            || receiptReturn == Guid.Empty || reversalId == Guid.Empty || string.IsNullOrWhiteSpace(fingerprint) || fingerprint.Length > 64)
        { throw new DomainException("production_cancellation_invalid", "Solo se anula una orden terminada, con fecha igual o posterior a su cierre."); }
        ProductionRules.Date(date);
        var cleanReason = ProductionRules.Text(reason, 300);
        CancellationDate = date; CancellationReason = cleanReason; CancellationFingerprint = fingerprint;
        ConsumptionReturnId = consumptionReturn; ReceiptReturnId = receiptReturn; ReversalJournalEntryId = reversalId;
        CancelledAtUtc = now; CancelledBy = actor; Status = ProductionOrderStatus.Cancelled;
    }

    public void RequireDraft()
    {
        if (Status != ProductionOrderStatus.Draft) { throw new ConflictException("production_order_not_draft", "La orden ya se terminó o anuló; no se vuelve a producir."); }
    }
}

public sealed class ProductionOrderMaterial : ITenantOwned
{
    private ProductionOrderMaterial() { }
    internal ProductionOrderMaterial(Guid tenantId, Guid orderId, Guid productId, decimal quantity, decimal unitCost)
    { TenantId = tenantId; OrderId = orderId; ProductId = productId; ExpectedQuantity = quantity; ExpectedUnitCost = unitCost; ExpectedCost = ProductionRules.Money(StockBalance.RoundAmount(quantity * unitCost)); }
    public Guid TenantId { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid ProductId { get; private set; }
    public decimal ExpectedQuantity { get; private set; }
    public decimal ExpectedUnitCost { get; private set; }
    public decimal ExpectedCost { get; private set; }
    public decimal? ActualQuantity { get; private set; }
    public decimal? ActualUnitCost { get; private set; }
    public decimal? ActualCost { get; private set; }
    internal void Complete(decimal quantity, decimal unitCost, decimal cost)
    { ActualQuantity = ProductionRules.Quantity(quantity, true); ActualUnitCost = unitCost; ActualCost = ProductionRules.Money(cost); }
}
