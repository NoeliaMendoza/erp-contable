using ERP.Infrastructure.Persistence;
using ERP.Modules.Platform.Contracts;
using ERP.Modules.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Platform.Services;

internal sealed class AtsInformantProvider(PlatformDbContext db) : IAtsInformantProvider
{
    public Task<IReadOnlyList<AtsInformant>> ListAsync(CancellationToken ct) =>
        db.InTenantTransactionAsync<IReadOnlyList<AtsInformant>>(async token =>
        {
            var taxpayers = await db.Taxpayers.AsNoTracking().OrderBy(row => row.Ruc)
                .Select(row => new { row.Id, row.Ruc, row.LegalName, row.ValidFrom }).ToListAsync(token);
            var establishments = await db.Establishments.AsNoTracking().Where(row => row.IsActive)
                .OrderBy(row => row.Code).Select(row => new { row.TaxpayerId, row.Code }).ToListAsync(token);
            var codes = establishments.ToLookup(row => row.TaxpayerId, row => row.Code);
            return taxpayers.Select(row => new AtsInformant(row.Ruc, row.LegalName, row.ValidFrom, codes[row.Id].ToArray())).ToArray();
        }, ct);
}
