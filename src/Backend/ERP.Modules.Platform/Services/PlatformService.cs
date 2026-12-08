using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Platform.Data;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ERP.Modules.Platform.Services;

/// <summary>Casos de uso del módulo Platform. Toda lectura tenant-scoped ocurre dentro de una transacción (contexto RLS).</summary>
public sealed class PlatformService(PlatformDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken)
    {
        var userId = tenant.UserId ?? throw new UnauthorizedAccessException();

        return db.InTenantTransactionAsync(async ct =>
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, ct);

            // Sin tenant activo: RLS solo muestra membresías del propio usuario y sus tenants.
            var memberships = await db.Memberships.AsNoTracking()
                .Where(m => m.UserId == userId && m.Status == MembershipStatus.Active)
                .Join(db.Tenants.Where(t => t.Status == TenantStatus.Active), m => m.TenantId, t => t.Id, (m, t) => t)
                .OrderBy(t => t.Name)
                .Select(t => new MembershipResponse(t.Id, t.Name))
                .ToListAsync(ct);

            return new MyProfileResponse(user.Id, user.Email, user.DisplayName, memberships);
        }, cancellationToken);
    }

    public Task<CurrentTenantResponse> GetCurrentTenantAsync(CancellationToken cancellationToken)
    {
        var tenantId = tenant.RequireTenantId();

        return db.InTenantTransactionAsync(async ct =>
        {
            var entity = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tenantId, ct)
                ?? throw new NotFoundException("Empresa", tenantId);

            var features = await db.TenantFeatures.AsNoTracking()
                .Where(f => f.IsEnabled)
                .Select(f => f.FeatureCode)
                .OrderBy(f => f)
                .ToListAsync(ct);

            return new CurrentTenantResponse(
                entity.Id,
                entity.Name,
                entity.Status.ToString(),
                features,
                [.. tenant.Permissions.Order(StringComparer.Ordinal)]);
        }, cancellationToken);
    }

    public async Task<CurrentTenantResponse> UpdateTenantSettingsAsync(UpdateTenantSettingsRequest request, CancellationToken cancellationToken)
    {
        return await db.InTenantTransactionAsync(async ct =>
        {
            var tenantId = tenant.RequireTenantId();
            var entity = await db.Tenants.SingleOrDefaultAsync(t => t.Id == tenantId, ct)
                ?? throw new NotFoundException("Empresa", tenantId);
            entity.Rename(request.Name);
            RecordAudit("tenant.settings.updated", "tenant");
            await db.SaveChangesAsync(ct);
            return await GetCurrentTenantAsync(ct);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<BranchResponse>> ListBranchesAsync(CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<BranchResponse>>(async ct =>
            await db.Branches.AsNoTracking()
                .OrderBy(b => b.Code)
                .Select(b => new BranchResponse(b.Id, b.Code, b.Name, b.Address, b.City, b.IsActive))
                .ToListAsync(ct),
            cancellationToken);

    public Task<BranchResponse> GetBranchAsync(Guid id, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
            await db.Branches.AsNoTracking()
                .Where(b => b.Id == id)
                .Select(b => new BranchResponse(b.Id, b.Code, b.Name, b.Address, b.City, b.IsActive))
                .SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Sucursal", id),
            cancellationToken);

    public async Task<BranchResponse> CreateBranchAsync(CreateBranchRequest request, CancellationToken cancellationToken)
    {
        var tenantId = tenant.RequireTenantId();
        var branch = Branch.Create(
            Guid.CreateVersion7(), tenantId, request.Code, request.Name, request.Address, request.City,
            clock.GetUtcNow(), tenant.UserId);

        db.Branches.Add(branch);
        RecordAudit("branch.created", $"branch:{branch.Id:D}");
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("branch_code_duplicated", $"Ya existe una sucursal con el código '{branch.Code}'.");
        }

        return new BranchResponse(branch.Id, branch.Code, branch.Name, branch.Address, branch.City, branch.IsActive);
    }

    public async Task<BranchResponse> SetBranchStatusAsync(Guid id, bool isActive, CancellationToken cancellationToken)
    {
        return await db.InTenantTransactionAsync(async ct =>
        {
            var branch = await db.Branches.SingleOrDefaultAsync(b => b.Id == id, ct)
                ?? throw new NotFoundException("Sucursal", id);
            branch.SetActive(isActive);
            RecordAudit(isActive ? "branch.activated" : "branch.suspended", $"branch:{id:D}");
            await db.SaveChangesAsync(ct);
            return new BranchResponse(branch.Id, branch.Code, branch.Name, branch.Address, branch.City, branch.IsActive);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<TaxpayerResponse>> ListTaxpayersAsync(CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<TaxpayerResponse>>(async ct =>
        {
            var taxpayers = await db.Taxpayers.AsNoTracking().OrderBy(t => t.Ruc).ToListAsync(ct);
            var establishments = await db.Establishments.AsNoTracking().OrderBy(e => e.Code).ToListAsync(ct);
            var points = await db.EmissionPoints.AsNoTracking().OrderBy(p => p.Code).ToListAsync(ct);

            return [.. taxpayers.Select(t => new TaxpayerResponse(
                t.Id, t.Ruc, t.LegalName, t.TradeName, t.Kind.ToString(), t.KeepsAccounting, t.IsWithholdingAgent,
                t.SpecialTaxpayerResolution, t.TaxRegimeCode, t.ValidFrom,
                [.. establishments.Where(e => e.TaxpayerId == t.Id).Select(e => new EstablishmentResponse(
                    e.Id, e.Code, e.Name, e.Address, e.BranchId, e.IsActive,
                    [.. points.Where(p => p.EstablishmentId == e.Id).Select(p => new EmissionPointResponse(p.Id, p.Code, p.Description, p.IsActive))]))]))];
        }, cancellationToken);

    public async Task<TaxpayerResponse> UpdateTaxpayerAsync(Guid id, UpdateTaxpayerRequest request, CancellationToken cancellationToken)
    {
        return await db.InTenantTransactionAsync(async ct =>
        {
            var taxpayer = await db.Taxpayers.SingleOrDefaultAsync(t => t.Id == id, ct)
                ?? throw new NotFoundException("Contribuyente", id);
            taxpayer.Update(request.Ruc, request.LegalName, request.TradeName, request.KeepsAccounting, request.SpecialTaxpayerResolution,
                request.IsWithholdingAgent, request.TaxRegimeCode);
            RecordAudit("taxpayer.updated", $"taxpayer:{id:D}");
            await SaveWithUniqueConflictAsync("taxpayer_ruc_duplicated", "Ya existe un contribuyente con ese RUC en la empresa.", ct);
            return (await ListTaxpayersAsync(ct)).Single(t => t.Id == id);
        }, cancellationToken);
    }

    public async Task<EstablishmentResponse> UpdateEstablishmentAsync(Guid id, UpdateEstablishmentRequest request, CancellationToken cancellationToken)
    {
        return await db.InTenantTransactionAsync(async ct =>
        {
            var establishment = await db.Establishments.SingleOrDefaultAsync(e => e.Id == id, ct)
                ?? throw new NotFoundException("Establecimiento", id);
            if (request.BranchId is { } branchId && !await db.Branches.AnyAsync(b => b.Id == branchId, ct))
                throw new NotFoundException("Sucursal", branchId);
            establishment.Update(request.BranchId, request.Name, request.Address, request.IsActive);
            RecordAudit(request.IsActive ? "establishment.updated" : "establishment.suspended", $"establishment:{id:D}");
            await db.SaveChangesAsync(ct);
            var points = await db.EmissionPoints.AsNoTracking().Where(p => p.EstablishmentId == id)
                .OrderBy(p => p.Code).Select(p => new EmissionPointResponse(p.Id, p.Code, p.Description, p.IsActive)).ToListAsync(ct);
            return new EstablishmentResponse(establishment.Id, establishment.Code, establishment.Name, establishment.Address, establishment.BranchId, establishment.IsActive, points);
        }, cancellationToken);
    }

    public async Task<EstablishmentResponse> CreateEstablishmentAsync(CreateEstablishmentRequest request, CancellationToken cancellationToken)
    {
        return await db.InTenantTransactionAsync(async ct =>
        {
            var tenantId = tenant.RequireTenantId();
            if (!await db.Taxpayers.AnyAsync(t => t.Id == request.TaxpayerId, ct))
                throw new NotFoundException("Contribuyente", request.TaxpayerId);
            if (request.BranchId is { } branchId && !await db.Branches.AnyAsync(b => b.Id == branchId, ct))
                throw new NotFoundException("Sucursal", branchId);
            var entity = Establishment.Create(Guid.CreateVersion7(), tenantId, request.TaxpayerId, request.BranchId,
                request.Code, request.Name, request.Address);
            db.Establishments.Add(entity);
            RecordAudit("establishment.created", $"establishment:{entity.Id:D}");
            await SaveWithUniqueConflictAsync("establishment_code_duplicated", "Ya existe un establecimiento con ese código para el contribuyente.", ct);
            return new EstablishmentResponse(entity.Id, entity.Code, entity.Name, entity.Address, entity.BranchId, entity.IsActive, []);
        }, cancellationToken);
    }

    public async Task<EmissionPointResponse> UpdateEmissionPointAsync(Guid id, UpdateEmissionPointRequest request, CancellationToken cancellationToken)
    {
        return await db.InTenantTransactionAsync(async ct =>
        {
            var point = await db.EmissionPoints.SingleOrDefaultAsync(p => p.Id == id, ct)
                ?? throw new NotFoundException("Punto de emisión", id);
            point.Update(request.Description, request.IsActive);
            RecordAudit(request.IsActive ? "emission_point.updated" : "emission_point.suspended", $"emission-point:{id:D}");
            await db.SaveChangesAsync(ct);
            return new EmissionPointResponse(point.Id, point.Code, point.Description, point.IsActive);
        }, cancellationToken);
    }

    public async Task<EmissionPointResponse> CreateEmissionPointAsync(CreateEmissionPointRequest request, CancellationToken cancellationToken)
    {
        return await db.InTenantTransactionAsync(async ct =>
        {
            var tenantId = tenant.RequireTenantId();
            if (!await db.Establishments.AnyAsync(e => e.Id == request.EstablishmentId, ct))
                throw new NotFoundException("Establecimiento", request.EstablishmentId);
            var entity = EmissionPoint.Create(Guid.CreateVersion7(), tenantId, request.EstablishmentId, request.Code, request.Description);
            db.EmissionPoints.Add(entity);
            RecordAudit("emission_point.created", $"emission-point:{entity.Id:D}");
            await SaveWithUniqueConflictAsync("emission_point_code_duplicated", "Ya existe un punto de emisión con ese código para el establecimiento.", ct);
            return new EmissionPointResponse(entity.Id, entity.Code, entity.Description, entity.IsActive);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<AuditEntryResponse>> GetAuditAsync(DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        Guid? actorUserId, string? action, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<AuditEntryResponse>>(async ct =>
        {
            var query = from entry in db.AuditEntries.AsNoTracking()
                        join user in db.Users.AsNoTracking() on entry.ActorUserId equals user.Id into users
                        from user in users.DefaultIfEmpty()
                        select new { entry, user };
            if (fromUtc is { } from) query = query.Where(x => x.entry.AtUtc >= from);
            if (toUtc is { } to) query = query.Where(x => x.entry.AtUtc <= to);
            if (actorUserId is { } actor) query = query.Where(x => x.entry.ActorUserId == actor);
            if (!string.IsNullOrWhiteSpace(action)) query = query.Where(x => x.entry.Action == action.Trim());
            return await query.OrderByDescending(x => x.entry.AtUtc).Take(200)
                .Select(x => new AuditEntryResponse(x.entry.Id, x.entry.TenantId, x.entry.ActorUserId, x.user == null ? null : x.user.Email,
                    x.entry.AtUtc, x.entry.Action, x.entry.Reference))
                .ToListAsync(ct);
        }, cancellationToken);

    private void RecordAudit(string action, string? reference) =>
        db.AuditEntries.Add(PlatformAuditEntry.Create(tenant.RequireTenantId(), tenant.UserId, clock.GetUtcNow(), action, reference));

    private async Task SaveWithUniqueConflictAsync(string code, string message, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException(code, message);
        }
    }
}
