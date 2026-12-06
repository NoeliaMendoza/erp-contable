using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Sales.Models;

public sealed class SaleReceivedWithholding : ITenantOwned
{
    private SaleReceivedWithholding() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid SaleId { get; private set; }
    public DateOnly WithholdingDate { get; private set; }
    public string Authorization { get; private set; } = string.Empty;
    public decimal IncomeTax { get; private set; }
    public decimal Vat { get; private set; }
    public DateTimeOffset RecordedAtUtc { get; private set; }
    public Guid? RecordedBy { get; private set; }

    internal static SaleReceivedWithholding Create(Sale sale, DateOnly date, string authorization, decimal incomeTax, decimal vat,
        DateTimeOffset now, Guid? actor) => new()
        {
            Id = Guid.CreateVersion7(),
            TenantId = sale.TenantId,
            SaleId = sale.Id,
            WithholdingDate = date,
            Authorization = authorization,
            IncomeTax = incomeTax,
            Vat = vat,
            RecordedAtUtc = now,
            RecordedBy = actor,
        };
}
