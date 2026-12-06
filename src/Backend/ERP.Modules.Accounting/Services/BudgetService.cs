using System.Data;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ERP.Modules.Accounting.Services;

public sealed class BudgetService(AccountingDbContext db, ITenantContext tenant, TimeProvider clock,
    SharedTenantTransactionContext shared, IAccountingPeriodService periods) : IBudgetExecutionService
{
    public Task<BudgetOptionsResponse> OptionsAsync(CancellationToken ct) =>
        db.InRepeatableSnapshotAsync(shared, async token =>
        {
            var accounts = await db.Accounts.AsNoTracking().Where(a => a.IsActive && a.AllowsPosting
                && (a.Kind == AccountKind.Income || a.Kind == AccountKind.Expense))
                .OrderBy(a => a.Code).Select(a => new BudgetAccountOption(a.Id, a.Code, a.Name,
                    a.Kind.ToString(), a.NormalBalance.ToString())).ToListAsync(token);
            var centers = await db.CostCenters.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Code).ToListAsync(token);
            return new BudgetOptionsResponse(accounts, centers.Select(CostCenterService.ToResponse).ToList());
        }, ct);

    public Task<BudgetLineResponse> SaveAsync(SaveBudgetRequest request, CancellationToken ct)
    {
        BudgetLine.Validate(request.Year, request.Month, request.Amount);
        return db.InTenantTransactionAsync(shared, async token =>
        {
            // Tras esperar al bloqueo mensual hay que leer los commits recién confirmados.
            // Una instantánea REPEATABLE READ anterior no sirve para la política «sin ejecución».
            if (db.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            {
                throw new DomainException("budget_transaction_isolation_invalid", "La escritura del presupuesto requiere una transacción READ COMMITTED.");
            }

            var start = new DateOnly(request.Year, request.Month, 1);
            var end = new DateOnly(request.Year, request.Month, DateTime.DaysInMonth(request.Year, request.Month));
            await periods.RequireOpenForPostingAsync(start, token);
            await periods.RequireOpenForPostingAsync(end, token);
            await BudgetMonthLock.AcquireAsync(db, tenant.RequireTenantId(), start, true, token);

            // Política conservadora: ningún presupuesto del mes cambia después de contabilizar ejecución.
            if (await db.JournalEntries.AnyAsync(e => e.Status != JournalEntryStatus.Draft
                && e.AccountingDate >= start && e.AccountingDate <= end, token))
            {
                throw new ConflictException("budget_month_has_execution", "El mes ya tiene ejecución contabilizada; su presupuesto no puede modificarse.");
            }

            var account = await db.Accounts.FromSqlInterpolated($"SELECT * FROM accounting.accounts WHERE id = {request.AccountId} FOR SHARE")
                .AsNoTracking().SingleOrDefaultAsync(token);
            if (account is null || !account.IsActive || !account.AllowsPosting
                || account.Kind is not (AccountKind.Income or AccountKind.Expense))
            {
                throw new DomainException("budget_account_not_available", "Seleccione una cuenta activa de movimiento de ingresos o costos/gastos de esta empresa.");
            }

            if (request.CostCenterId is { } centerId)
            {
                var center = await db.CostCenters.FromSqlInterpolated($"SELECT * FROM accounting.cost_centers WHERE id = {centerId} FOR SHARE")
                    .AsNoTracking().SingleOrDefaultAsync(token);
                if (center is null || !center.IsActive)
                {
                    throw new DomainException("budget_cost_center_not_available", "Seleccione un centro activo de esta empresa o «sin centro».");
                }
            }

            var budget = await db.BudgetLines.SingleOrDefaultAsync(b => b.Year == request.Year && b.Month == request.Month
                && b.AccountId == request.AccountId && b.CostCenterId == request.CostCenterId, token);
            if (budget is null)
            {
                budget = BudgetLine.Create(tenant.RequireTenantId(), request.Year, request.Month, request.AccountId,
                    request.CostCenterId, request.Amount, clock.GetUtcNow(), tenant.UserId);
                db.BudgetLines.Add(budget);
            }
            else
            {
                budget.ChangeAmount(request.Amount, clock.GetUtcNow(), tenant.UserId);
            }

            await db.SaveChangesAsync(token);
            return new BudgetLineResponse(budget.Id, budget.Year, budget.Month, budget.AccountId, budget.CostCenterId,
                budget.Amount, budget.CreatedAtUtc, budget.CreatedBy, budget.UpdatedAtUtc, budget.UpdatedBy);
        }, ct);
    }

    public Task<BudgetExecutionReport> GetAsync(BudgetExecutionQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        BudgetLine.Validate(query.Year, query.Month ?? 1, 0m);
        if ((query.WithoutCenter && query.CostCenterId.HasValue) || query.AccountId == Guid.Empty || query.CostCenterId == Guid.Empty)
        {
            throw new DomainException("budget_filter_invalid", "Use un centro válido o «sin centro», y una cuenta válida.");
        }

        return db.InRepeatableSnapshotAsync(shared, ct => ReadAsync(query, ct), cancellationToken);
    }

    private async Task<BudgetExecutionReport> ReadAsync(BudgetExecutionQuery query, CancellationToken ct)
    {
        var start = new DateOnly(query.Year, query.Month ?? 1, 1);
        var endMonth = query.Month ?? 12;
        var end = new DateOnly(query.Year, endMonth, DateTime.DaysInMonth(query.Year, endMonth));
        var draft = (int)JournalEntryStatus.Draft;
        // Una única sentencia conserva la instantánea incluso en una transacción READ COMMITTED del llamador.
        var rows = await db.Database.SqlQuery<ExecutionRow>($"""
            WITH actuals AS (
                SELECT l.account_id, l.cost_center_id, EXTRACT(MONTH FROM e.accounting_date)::int AS month,
                       SUM(l.debit)::numeric AS debit, SUM(l.credit)::numeric AS credit
                FROM accounting.journal_entry_lines l
                JOIN accounting.journal_entries e ON e.id = l.journal_entry_id
                WHERE e.status <> {draft} AND e.accounting_date >= {start} AND e.accounting_date <= {end}
                GROUP BY l.account_id, l.cost_center_id, EXTRACT(MONTH FROM e.accounting_date)
            ), plans AS (
                SELECT id, account_id, cost_center_id, month, amount
                FROM accounting.budget_lines WHERE year = {query.Year}
                  AND month >= {start.Month} AND month <= {endMonth}
            ), combined AS (
                SELECT COALESCE(p.account_id, a.account_id) AS account_id,
                       COALESCE(p.cost_center_id, a.cost_center_id) AS cost_center_id,
                       COALESCE(p.month, a.month) AS month, p.id AS budget_id,
                       COALESCE(p.amount, 0)::numeric AS budget,
                       COALESCE(a.debit, 0)::numeric AS debit, COALESCE(a.credit, 0)::numeric AS credit
                FROM plans p FULL JOIN actuals a ON p.account_id = a.account_id AND p.month = a.month
                     AND p.cost_center_id IS NOT DISTINCT FROM a.cost_center_id
            )
            SELECT a.id AS account_id, a.code AS account_code, a.name AS account_name, a.kind,
                   x.month, x.cost_center_id, c.code AS cost_center_code,
                   COALESCE(c.name, 'Sin centro') AS cost_center_name, COALESCE(c.is_active, true) AS center_is_active,
                   x.budget_id, x.budget,
                   CASE WHEN a.kind = 'Income' THEN x.credit - x.debit ELSE x.debit - x.credit END AS actual
            FROM combined x JOIN accounting.accounts a ON a.id = x.account_id
            LEFT JOIN accounting.cost_centers c ON c.id = x.cost_center_id
            WHERE a.kind IN ('Income', 'Expense')
            ORDER BY a.code, x.month, c.code NULLS FIRST
            """).ToListAsync(ct);

        var all = rows.Select(r => new BudgetExecutionLine(r.AccountId, r.AccountCode, r.AccountName, r.Kind,
            r.Month, r.CostCenterId, r.CostCenterCode, r.CostCenterName, r.CenterIsActive, r.BudgetId,
            r.Budget, r.Actual, r.Actual - r.Budget, r.Kind == nameof(AccountKind.Income)
                ? r.Actual >= r.Budget : r.Actual <= r.Budget)).ToList();
        var filtered = all.Where(l => (!query.AccountId.HasValue || l.AccountId == query.AccountId)
            && (!query.CostCenterId.HasValue || l.CostCenterId == query.CostCenterId)
            && (!query.WithoutCenter || l.CostCenterId is null)).ToList();
        var totals = Totals(all);
        var assigned = Totals(all.Where(l => l.CostCenterId.HasValue));
        var without = Totals(all.Where(l => !l.CostCenterId.HasValue));
        var reconciled = totals.IncomeActual == assigned.IncomeActual + without.IncomeActual
            && totals.ExpenseActual == assigned.ExpenseActual + without.ExpenseActual
            && totals.IncomeBudget == assigned.IncomeBudget + without.IncomeBudget
            && totals.ExpenseBudget == assigned.ExpenseBudget + without.ExpenseBudget;
        var months = Enumerable.Range(start.Month, endMonth - start.Month + 1)
            .Select(month => new BudgetMonthlyTotal(month, Totals(filtered.Where(l => l.Month == month)))).ToList();
        return new BudgetExecutionReport(query.Year, query.Month, query.AccountId, query.CostCenterId, query.WithoutCenter,
            filtered, Totals(filtered), months, new BudgetExecutionReconciliation(totals, assigned, without, reconciled));
    }

    private static BudgetExecutionTotals Totals(IEnumerable<BudgetExecutionLine> lines)
    {
        var items = lines.ToList();
        return new BudgetExecutionTotals(items.Where(l => l.Kind == "Income").Sum(l => l.Budget),
            items.Where(l => l.Kind == "Income").Sum(l => l.Actual),
            items.Where(l => l.Kind == "Expense").Sum(l => l.Budget),
            items.Where(l => l.Kind == "Expense").Sum(l => l.Actual));
    }

    private sealed record ExecutionRow(Guid AccountId, string AccountCode, string AccountName, string Kind,
        int Month, Guid? CostCenterId, string? CostCenterCode, string CostCenterName, bool CenterIsActive,
        Guid? BudgetId, decimal Budget, decimal Actual);
}
