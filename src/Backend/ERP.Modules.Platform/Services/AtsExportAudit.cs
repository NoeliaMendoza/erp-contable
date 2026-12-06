using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Platform.Contracts;
using ERP.Modules.Platform.Data;
using ERP.Modules.Platform.Models;

namespace ERP.Modules.Platform.Services;

internal sealed class AtsExportAudit(PlatformDbContext db, ITenantContext tenant, TimeProvider clock) : IAtsExportAudit
{
    public Task RecordAsync(DateOnly month, string ruc, string normativeVersion, string sha256, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            db.AtsExports.Add(new AtsExportEvent(Guid.CreateVersion7(), tenant.RequireTenantId(), tenant.UserId,
                month, ruc, normativeVersion, sha256, clock.GetUtcNow()));
            return await db.SaveChangesAsync(token);
        }, ct);
}
