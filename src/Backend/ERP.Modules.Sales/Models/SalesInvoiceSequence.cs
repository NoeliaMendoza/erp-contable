using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;

namespace ERP.Modules.Sales.Models;

/// <summary>Tenant scoped counter locked and incremented inside the sale's shared transaction.</summary>
public sealed class SalesInvoiceSequence : ITenantOwned
{
    private SalesInvoiceSequence() { }

    public Guid TenantId { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public Guid EmissionPointId { get; private set; }
    public string DocumentTypeCode { get; private set; } = string.Empty;
    public long LastNumber { get; private set; }

    public static SalesInvoiceSequence Create(
        Guid tenantId,
        Guid establishmentId,
        Guid emissionPointId,
        string documentTypeCode)
    {
        return new SalesInvoiceSequence
        {
            TenantId = tenantId,
            EstablishmentId = establishmentId,
            EmissionPointId = emissionPointId,
            DocumentTypeCode = documentTypeCode,
        };
    }

    public long Advance()
    {
        if (LastNumber >= 999_999_999)
            throw new DomainException("sales_invoice_sequence_exhausted", "El secuencial de factura alcanzó nueve dígitos.");
        return ++LastNumber;
    }
}
