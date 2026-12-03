using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Inventory.Models;

/// <summary>
/// Toma física verificable de un artículo en una bodega (INV-05).
/// Captura la existencia y el costo promedio registrados en el momento del conteo junto con la secuencia del saldo,
/// permite revisar la diferencia antes de confirmar y conserva el vínculo con el ajuste, movimiento de kardex y asiento.
/// </summary>
public sealed class PhysicalCount : ITenantOwned
{
    public const decimal MaxQuantity = 100_000_000_000_000m;

    private PhysicalCount()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid WarehouseId { get; private set; }

    public Guid ProductId { get; private set; }

    public decimal Recorded { get; private set; }

    public decimal Counted { get; private set; }

    public decimal UnitCost { get; private set; }

    public decimal? AppliedUnitCost { get; private set; }

    public decimal? AdjustmentCost { get; private set; }

    public long BalanceSequence { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset? AppliedAt { get; private set; }

    public Guid? AppliedBy { get; private set; }

    public Guid? MovementId { get; private set; }

    public Guid? AdjustmentId { get; private set; }

    public Guid? JournalEntryId { get; private set; }

    public decimal Difference => Counted - Recorded;

    public static PhysicalCount Create(
        Guid id,
        Guid tenantId,
        Guid warehouseId,
        Guid productId,
        decimal counted,
        decimal recorded,
        decimal unitCost,
        long balanceSequence,
        DateTimeOffset nowUtc,
        Guid? userId)
    {
        if (id == Guid.Empty || !IsValidCounted(counted))
        {
            throw new DomainException("physical_count_invalid",
                "Indique un identificador y una cantidad no negativa con hasta cuatro decimales.");
        }

        return new PhysicalCount
        {
            Id = id,
            TenantId = tenantId,
            WarehouseId = warehouseId,
            ProductId = productId,
            Counted = counted,
            Recorded = recorded,
            UnitCost = unitCost,
            BalanceSequence = balanceSequence,
            CreatedAt = nowUtc,
            CreatedBy = userId,
        };
    }

    public void ApplyWithoutDifference(DateTimeOffset nowUtc, Guid? userId)
    {
        if (Difference != 0m)
        {
            throw new DomainException("physical_count_difference_requires_adjustment",
                "Un conteo con diferencia debe aplicarse mediante ajuste.");
        }

        AdjustmentCost = 0m;
        AppliedAt = nowUtc;
        AppliedBy = userId;
    }

    public void ApplyWithAdjustment(
        Guid adjustmentId,
        Guid movementId,
        Guid journalEntryId,
        decimal appliedUnitCost,
        decimal adjustmentCost,
        DateTimeOffset nowUtc,
        Guid? userId)
    {
        AppliedUnitCost = appliedUnitCost;
        AdjustmentCost = adjustmentCost;
        AdjustmentId = adjustmentId;
        MovementId = movementId;
        JournalEntryId = journalEntryId;
        AppliedAt = nowUtc;
        AppliedBy = userId;
    }

    public static bool IsValidCounted(decimal counted) =>
        counted >= 0m && counted < MaxQuantity && decimal.Round(counted, StockBalance.QuantityScale) == counted;
}
