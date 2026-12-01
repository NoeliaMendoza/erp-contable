using System.Globalization;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ERP.Modules.Accounting.Services;

/// <summary>
/// Catálogo de períodos contables por empresa e historial de sus transiciones
/// (ACC-04, segunda entrega de #36, PR A).
/// </summary>
/// <remarks>
/// <para>
/// <b>Esta etapa no bloquea contabilizaciones.</b> <c>AccountingPostingService</c> todavía no
/// consulta este catálogo, así que cerrar un período aún no impide asientos nuevos con esa fecha.
/// Conectar la regla es el PR B y depende de #35 y de la siembra de períodos de cada empresa.
/// </para>
/// <para>
/// Todas las operaciones corren dentro de <c>InTenantTransactionAsync</c>, de modo que la empresa
/// sale del <see cref="ITenantContext"/> confiable y RLS filtra en la base. La transición y su
/// evento de historial se guardan en la <b>misma</b> transacción.
/// </para>
/// </remarks>
public sealed class AccountingPeriodService(AccountingDbContext db, ITenantContext tenant, TimeProvider clock)
{
    private const string OverlapConstraint = "ex_accounting_periods_no_overlap";
    private const string NameIndex = "ix_accounting_periods_tenant_id_name";

    public Task<PagedResult<AccountingPeriodResponse>> ListAsync(PageRequest page, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            var query = db.AccountingPeriods.AsNoTracking();
            var count = await query.CountAsync(ct);
            var items = await query
                .OrderByDescending(p => p.StartDate).ThenByDescending(p => p.Id)
                .Skip(page.Skip).Take(page.SafePageSize)
                .Select(p => ToResponse(p))
                .ToListAsync(ct);
            return new PagedResult<AccountingPeriodResponse>(items, count, page.SafePage, page.SafePageSize);
        }, cancellationToken);

    public Task<AccountingPeriodResponse> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct => ToResponse(await FindAsync(id, ct)), cancellationToken);

    /// <summary>Historial completo del período, del hecho más antiguo al más reciente.</summary>
    public Task<IReadOnlyList<AccountingPeriodEventResponse>> HistoryAsync(Guid id, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            // Se comprueba el período para distinguir «sin historial» de «no existe en esta empresa».
            _ = await FindAsync(id, ct);
            return (IReadOnlyList<AccountingPeriodEventResponse>)await db.AccountingPeriodEvents.AsNoTracking()
                .Where(e => e.PeriodId == id)
                .OrderBy(e => e.AtUtc).ThenBy(e => e.Id)
                .Select(e => new AccountingPeriodEventResponse(e.Id, e.PeriodId, e.Action.ToString(), e.Reason, e.AtUtc, e.ByUser))
                .ToListAsync(ct);
        }, cancellationToken);

    /// <summary>Crea un período mensual. No crea nada si el mes ya existe o se superpone con otro.</summary>
    public Task<AccountingPeriodResponse> CreateMonthAsync(int year, int month, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            await LockPeriodsAsync(ct);
            var period = AccountingPeriod.ForMonth(tenant.RequireTenantId(), year, month, clock.GetUtcNow(), tenant.UserId);
            await EnsureFreeAsync(period.StartDate, period.EndDate, period.Name, ct);
            Add(period, AccountingPeriodAction.Created, reason: null);
            await SaveAsync(period.Name, ct);
            return ToResponse(period);
        }, cancellationToken);

    /// <summary>
    /// Genera los doce meses de un año. Un mes que ya existe se <b>deja intacto</b>: no se
    /// sobrescribe, no se renombra y no se reabre si está cerrado. Si algún mes choca con un
    /// período de otro rango, no se crea <b>ninguno</b>: la transacción completa se revierte y el
    /// año queda como estaba, para no dejar resultados parciales.
    /// </summary>
    public Task<GenerateYearResponse> GenerateYearAsync(int year, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            await LockPeriodsAsync(ct);
            var tenantId = tenant.RequireTenantId();
            var now = clock.GetUtcNow();
            var yearStart = new DateOnly(year, 1, 1);
            var yearEnd = new DateOnly(year, 12, 31);
            var existing = await db.AccountingPeriods.AsNoTracking()
                .Where(p => p.StartDate <= yearEnd && yearStart <= p.EndDate)
                .ToListAsync(ct);

            var periods = new List<AccountingPeriod>(12);
            var created = 0;
            for (var month = 1; month <= 12; month++)
            {
                var start = new DateOnly(year, month, 1);
                var end = start.AddMonths(1).AddDays(-1);
                if (existing.FirstOrDefault(p => p.StartDate == start && p.EndDate == end) is { } already)
                {
                    periods.Add(already);
                    continue;
                }

                if (existing.FirstOrDefault(p => p.StartDate <= end && start <= p.EndDate) is { } clash)
                {
                    throw Overlap(clash);
                }

                var period = AccountingPeriod.ForMonth(tenantId, year, month, now, tenant.UserId);
                Add(period, AccountingPeriodAction.Created, reason: null);
                periods.Add(period);
                created++;
            }

            await SaveAsync(year.ToString(CultureInfo.InvariantCulture), ct);
            return new GenerateYearResponse(year, created, periods.Count - created,
                [.. periods.Select(ToResponse)]);
        }, cancellationToken);

    /// <summary>Cierre operativo con motivo opcional. Registra la transición y su evento juntos.</summary>
    public Task<AccountingPeriodResponse> CloseAsync(Guid id, string? reason, CancellationToken cancellationToken) =>
        TransitionAsync(id, AccountingPeriodAction.Closed, reason, cancellationToken);

    /// <summary>Reapertura con motivo obligatorio. No altera ningún asiento ya contabilizado.</summary>
    public Task<AccountingPeriodResponse> ReopenAsync(Guid id, string? reason, CancellationToken cancellationToken) =>
        TransitionAsync(id, AccountingPeriodAction.Reopened, reason, cancellationToken);

    private Task<AccountingPeriodResponse> TransitionAsync(
        Guid id, AccountingPeriodAction action, string? reason, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(async ct =>
        {
            // El bloqueo por empresa serializa las transiciones: dos cierres simultáneos no pueden
            // leer «Open» a la vez y dejar dos eventos de cierre para el mismo período.
            await LockPeriodsAsync(ct);
            var period = await FindAsync(id, ct);
            var now = clock.GetUtcNow();
            if (action == AccountingPeriodAction.Closed)
            {
                period.Close(reason, now, tenant.UserId);
            }
            else
            {
                period.Reopen(reason, now, tenant.UserId);
            }

            db.AccountingPeriodEvents.Add(AccountingPeriodEvent.Create(
                period.TenantId, period.Id, action, period.LastReason, now, tenant.UserId));
            await db.SaveChangesAsync(ct);
            return ToResponse(period);
        }, cancellationToken);

    private void Add(AccountingPeriod period, AccountingPeriodAction action, string? reason)
    {
        db.AccountingPeriods.Add(period);
        db.AccountingPeriodEvents.Add(AccountingPeriodEvent.Create(
            period.TenantId, period.Id, action, reason, period.CreatedAtUtc, period.CreatedBy));
    }

    private async Task<AccountingPeriod> FindAsync(Guid id, CancellationToken ct) =>
        await db.AccountingPeriods.SingleOrDefaultAsync(p => p.Id == id, ct)
        ?? throw new NotFoundException("Período contable", id);

    /// <summary>
    /// Comprobación previa para dar un mensaje útil; la garantía real es la restricción de
    /// exclusión de la base, que además cubre dos altas simultáneas.
    /// </summary>
    private async Task EnsureFreeAsync(DateOnly start, DateOnly end, string name, CancellationToken ct)
    {
        if (await db.AccountingPeriods.AsNoTracking()
            .FirstOrDefaultAsync(p => p.StartDate <= end && start <= p.EndDate, ct) is { } clash)
        {
            throw Overlap(clash);
        }

        if (await db.AccountingPeriods.AsNoTracking().AnyAsync(p => p.Name == name, ct))
        {
            throw Duplicate(name);
        }
    }

    /// <summary>Un bloqueo transaccional por empresa; se libera con el commit de esta transacción.</summary>
    private Task<int> LockPeriodsAsync(CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"accounting_periods:" + tenant.RequireTenantId()}, 0))", ct);

    private async Task SaveAsync(string name, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.ExclusionViolation,
            ConstraintName: OverlapConstraint,
        })
        {
            // Otra solicitud ganó la carrera: la transacción se revierte entera, sin año a medias.
            throw new ConflictException("period_overlaps_existing",
                "Otro período de esta empresa ocupa esas fechas. No se creó ninguno; revise el calendario y repita la operación.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: NameIndex,
        })
        {
            throw Duplicate(name);
        }
    }

    private static ConflictException Overlap(AccountingPeriod clash) =>
        new("period_overlaps_existing",
            $"El período «{clash.Name}» ({Label(clash.StartDate)} a {Label(clash.EndDate)}) ocupa esas fechas. "
            + "No se creó ningún período: resuelva la superposición y repita la operación.");

    private static ConflictException Duplicate(string name) =>
        new("period_name_duplicated", $"Ya existe un período llamado «{name}» en esta empresa.");

    private static string Label(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static AccountingPeriodResponse ToResponse(AccountingPeriod p) =>
        new(p.Id, p.Name, p.StartDate, p.EndDate, p.Status.ToString(),
            p.CreatedAtUtc, p.ClosedAtUtc, p.ReopenedAtUtc, p.LastReason);
}
