using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Sales.Models;

/// <summary>Corrección confirmada de una venta. Sus referencias de stock y contabilidad pueden faltar si no aplican.</summary>
public sealed class SaleReturn : ITenantOwned
{
    private readonly List<SaleReturnLine> _lines = [];

    private SaleReturn() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid SaleId { get; private set; }
    public DateOnly ReturnDate { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public Guid? StockMovementId { get; private set; }
    public Guid? JournalEntryId { get; private set; }
    public decimal StockCost { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public IReadOnlyList<SaleReturnLine> Lines => _lines;

    internal static SaleReturn Create(Guid id, Sale sale, DateOnly date, string reason,
        Guid? movementId, Guid? journalId, decimal stockCost, DateTimeOffset now, Guid? actorId,
        IReadOnlyList<SaleReturnLine> lines)
    {
        var correction = new SaleReturn
        {
            Id = id,
            TenantId = sale.TenantId,
            SaleId = sale.Id,
            ReturnDate = date,
            Reason = reason,
            StockMovementId = movementId,
            JournalEntryId = journalId,
            StockCost = stockCost,
            CreatedAtUtc = now,
            CreatedBy = actorId,
        };
        correction._lines.AddRange(lines);
        return correction;
    }
}

public sealed class SaleReturnLine : ITenantOwned
{
    private SaleReturnLine() { }

    public Guid TenantId { get; private set; }
    public Guid SaleId { get; private set; }
    public Guid SaleReturnId { get; private set; }
    public Guid SaleLineId { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal Subtotal { get; private set; }
    public decimal Tax { get; private set; }
    public decimal Discount { get; private set; }
    public string? LotAllocationsJson { get; internal set; }

    internal static SaleReturnLine Create(Guid correctionId, SaleLine original, SaleReturnAllocation allocation) => new()
    {
        TenantId = original.TenantId,
        SaleId = original.SaleId,
        SaleReturnId = correctionId,
        SaleLineId = original.Id,
        Quantity = allocation.Quantity,
        Subtotal = allocation.Subtotal,
        Tax = allocation.Tax,
        Discount = allocation.Discount,
    };
}
