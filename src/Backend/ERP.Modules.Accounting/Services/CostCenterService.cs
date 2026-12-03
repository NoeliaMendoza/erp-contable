using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

public sealed class CostCenterService(AccountingDbContext db, ITenantContext tenant, TimeProvider clock,
    SharedTenantTransactionContext shared)
{
    public Task<PagedResult<CostCenterResponse>> ListAsync(PageRequest page, bool? active, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var query = db.CostCenters.AsNoTracking();
            if (active is not null)
            {
                query = query.Where(c => c.IsActive == active);
            }

            if (page.Term is { } term)
            {
                var pattern = "%" + term.Replace("\\", "\\\\", StringComparison.Ordinal)
                    .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
                query = query.Where(c => EF.Functions.ILike(c.Code, pattern, "\\") || EF.Functions.ILike(c.Name, pattern, "\\"));
            }

            var count = await query.CountAsync(token);
            var rows = await query.OrderBy(c => c.Code).ThenBy(c => c.Id).Skip(page.Skip).Take(page.SafePageSize).ToListAsync(token);
            return new PagedResult<CostCenterResponse>(rows.Select(ToResponse).ToList(), count, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<CostCenterResponse> SaveAsync(Guid? id, SaveCostCenterRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            // Serializa altas/renombrados sin dejar una transacción abortada por el índice único.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({$"accounting_centers:{tenant.RequireTenantId():D}"}, 0))", token);
            var center = id.HasValue
                ? await db.CostCenters.SingleOrDefaultAsync(c => c.Id == id, token)
                    ?? throw new NotFoundException("Centro de costos", id.Value)
                : CostCenter.Create(tenant.RequireTenantId(), request.Code, request.Name, clock.GetUtcNow(), tenant.UserId);
            if (id.HasValue)
            {
                center.Update(request.Code, request.Name, clock.GetUtcNow(), tenant.UserId);
            }

            if (await db.CostCenters.AnyAsync(c => c.Code == center.Code && c.Id != center.Id, token))
            {
                throw new ConflictException("cost_center_code_exists", "El código ya existe en esta empresa.");
            }

            if (!id.HasValue)
            {
                db.CostCenters.Add(center);
            }

            await db.SaveChangesAsync(token);
            return ToResponse(center);
        }, ct);

    public Task<CostCenterResponse> GetAsync(Guid id, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token => ToResponse(await db.CostCenters.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == id, token) ?? throw new NotFoundException("Centro de costos", id)), ct);

    public Task<CostCenterResponse> SetStatusAsync(Guid id, bool active, CancellationToken ct) =>
        db.InTenantTransactionAsync(shared, async token =>
        {
            var center = await db.CostCenters.SingleOrDefaultAsync(c => c.Id == id, token)
                ?? throw new NotFoundException("Centro de costos", id);
            center.SetActive(active, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(token);
            return ToResponse(center);
        }, ct);

    internal static CostCenterResponse ToResponse(CostCenter center) => new(center.Id, center.Code, center.Name,
        center.IsActive, center.CreatedAtUtc, center.CreatedBy, center.UpdatedAtUtc, center.UpdatedBy);
}
