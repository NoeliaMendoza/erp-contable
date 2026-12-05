using ERP.Infrastructure.Persistence;
using ERP.Modules.Purchases.Data;
using ERP.Modules.Purchases.Models;
using ERP.Tributario.Sri;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Purchases.Services;

public sealed class PurchaseAtsDocumentSource(PurchasesDbContext db) : IAtsDocumentSource
{
    public Task<IReadOnlyList<AtsSourceDocument>> ListAsync(DateOnly from, DateOnly through, CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<AtsSourceDocument>>(async token =>
        {
            var purchases = await db.Purchases.AsNoTracking().Where(purchase => purchase.Status == PurchaseStatus.Confirmed
                && purchase.PurchaseDate >= from && purchase.PurchaseDate <= through)
                .Select(purchase => new { purchase.Id, purchase.Number, purchase.PurchaseDate, purchase.TotalCost })
                .ToListAsync(token);
            return purchases.Select(purchase => new AtsSourceDocument("purchase", purchase.Id, purchase.Number,
                purchase.PurchaseDate, purchase.TotalCost, null,
                [
                    new("ats_purchase_support_missing", "error", "Faltan los datos fiscales del comprobante y el código de sustento."),
                    new("ats_purchase_tax_breakdown_missing", "error", "Falta el desglose de bases imponibles e impuestos."),
                ])).ToArray();
        }, ct);
}
