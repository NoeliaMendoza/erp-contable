using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Platform.Contracts;
using ERP.Modules.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Platform.Services;

public sealed class ElectronicInvoiceIssuerProvider(
    PlatformDbContext db,
    ITenantContext tenant,
    SharedTenantTransactionContext sharedTransaction) : IElectronicInvoiceIssuerProvider
{
    public Task<ElectronicInvoiceIssuer> ResolveAsync(Guid? establishmentId, Guid? emissionPointId,
        CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            _ = tenant.RequireTenantId();
            var pointsQuery = db.EmissionPoints.AsNoTracking().Where(point => point.IsActive);
            if (emissionPointId is { } selectedPoint)
                pointsQuery = pointsQuery.Where(point => point.Id == selectedPoint);
            if (establishmentId is { } selectedEstablishment)
                pointsQuery = pointsQuery.Where(point => point.EstablishmentId == selectedEstablishment);

            var points = await pointsQuery.OrderBy(point => point.Code).ToListAsync(ct);
            var establishmentIds = points.Select(point => point.EstablishmentId).Distinct().ToArray();
            var establishments = await db.Establishments.AsNoTracking()
                .Where(item => item.IsActive && establishmentIds.Contains(item.Id))
                .ToListAsync(ct);
            var taxpayerIds = establishments.Select(item => item.TaxpayerId).Distinct().ToArray();
            var taxpayers = await db.Taxpayers.AsNoTracking()
                .Where(item => taxpayerIds.Contains(item.Id)).ToDictionaryAsync(item => item.Id, ct);

            var candidates = (from point in points
                              join establishment in establishments on point.EstablishmentId equals establishment.Id
                              join taxpayer in taxpayers.Values on establishment.TaxpayerId equals taxpayer.Id
                              select new ElectronicInvoiceIssuer(taxpayer.Id, taxpayer.Ruc, taxpayer.LegalName,
                                  taxpayer.TradeName, taxpayer.KeepsAccounting, taxpayer.SpecialTaxpayerResolution,
                                  establishment.Id, establishment.Code, establishment.Address, point.Id, point.Code))
                .ToArray();

            if (candidates.Length == 0)
            {
                throw new DomainException("sales_issuer_configuration_missing",
                    "Configure un contribuyente, establecimiento activo y punto de emisión activo en Plataforma.");
            }
            if (candidates.Length > 1)
            {
                throw new DomainException("sales_issuer_selection_required",
                    "Seleccione el establecimiento y punto de emisión para generar la factura simulada.");
            }
            return candidates[0];
        }, cancellationToken);
}
