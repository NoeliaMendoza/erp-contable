using System.Data;
using ERP.BuildingBlocks.Domain;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

/// <summary>
/// Calcula el balance de comprobación por fechas contables inclusivas (<c>[From, To]</c>) y cuenta
/// para la empresa activa (#36), reutilizable por los estados financieros futuros (#55).
/// Ejecuta una única consulta SQL sobre PostgreSQL (y abre aislamiento <see cref="IsolationLevel.RepeatableRead"/>
/// cuando no existe transacción activa) para garantizar que catálogo, movimientos y conteos
/// pertenezcan siempre a la misma instantánea MVCC, incluso dentro de una transacción ya iniciada.
/// </summary>
public sealed class TrialBalanceService(
    AccountingDbContext db,
    SharedTenantTransactionContext sharedTransaction) : ITrialBalanceService
{
    public Task<TrialBalanceReport> GetAsync(TrialBalanceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.From > query.To)
        {
            throw new DomainException("trial_balance_date_range_invalid",
                "La fecha inicial no puede ser posterior a la final.");
        }

        return ExecuteInSnapshotAsync(ct => ComputeAsync(query, ct), cancellationToken);
    }

    private async Task<T> ExecuteInSnapshotAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null || sharedTransaction.IsActive)
        {
            return await db.InTenantTransactionAsync(sharedTransaction, operation, cancellationToken);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var result = await operation(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<TrialBalanceReport> ComputeAsync(TrialBalanceQuery query, CancellationToken ct)
    {
        var filter = string.IsNullOrWhiteSpace(query.AccountFilter) ? null : query.AccountFilter.Trim();
        var draftStatus = (int)JournalEntryStatus.Draft;

        var rows = await db.Database
            .SqlQuery<TrialBalanceSnapshotRow>($"""
                WITH counts AS (
                    SELECT
                        COUNT(*) FILTER (WHERE e.accounting_date < {query.From})::int AS entries_before_from_count,
                        COUNT(*) FILTER (WHERE e.accounting_date >= {query.From} AND e.accounting_date <= {query.To})::int AS entries_in_period_count
                    FROM accounting.journal_entries e
                    WHERE e.status <> {draftStatus} AND e.accounting_date <= {query.To}
                ),
                movements AS (
                    SELECT
                        l.account_id,
                        COALESCE(SUM(CASE WHEN e.accounting_date < {query.From} THEN l.debit ELSE 0 END), 0)::numeric(18,2) AS opening_debit,
                        COALESCE(SUM(CASE WHEN e.accounting_date < {query.From} THEN l.credit ELSE 0 END), 0)::numeric(18,2) AS opening_credit,
                        COALESCE(SUM(CASE WHEN e.accounting_date >= {query.From} THEN l.debit ELSE 0 END), 0)::numeric(18,2) AS period_debit,
                        COALESCE(SUM(CASE WHEN e.accounting_date >= {query.From} THEN l.credit ELSE 0 END), 0)::numeric(18,2) AS period_credit
                    FROM accounting.journal_entry_lines l
                    INNER JOIN accounting.journal_entries e ON e.id = l.journal_entry_id
                    WHERE e.status <> {draftStatus} AND e.accounting_date <= {query.To}
                    GROUP BY l.account_id
                )
                SELECT
                    a.id AS account_id,
                    a.code AS code,
                    a.name AS name,
                    a.kind AS kind,
                    a.normal_balance AS normal_balance,
                    a.allows_posting AS allows_posting,
                    a.is_active AS is_active,
                    COALESCE(m.opening_debit, 0)::numeric(18,2) AS opening_debit,
                    COALESCE(m.opening_credit, 0)::numeric(18,2) AS opening_credit,
                    COALESCE(m.period_debit, 0)::numeric(18,2) AS period_debit,
                    COALESCE(m.period_credit, 0)::numeric(18,2) AS period_credit,
                    c.entries_before_from_count,
                    c.entries_in_period_count
                FROM accounting.accounts a
                CROSS JOIN counts c
                LEFT JOIN movements m ON m.account_id = a.id
                ORDER BY a.code
                """)
            .ToListAsync(ct);

        var entriesBeforeFromCount = rows.Count > 0 ? rows[0].EntriesBeforeFromCount : 0;
        var entriesInPeriodCount = rows.Count > 0 ? rows[0].EntriesInPeriodCount : 0;

        var allLines = new List<TrialBalanceLine>(rows.Count);
        foreach (var row in rows)
        {
            var closingDebit = row.OpeningDebit + row.PeriodDebit;
            var closingCredit = row.OpeningCredit + row.PeriodCredit;

            var openingNet = row.OpeningDebit - row.OpeningCredit;
            var closingNet = closingDebit - closingCredit;
            var naturalClosing = row.NormalBalance == nameof(NormalBalance.Debit) ? closingNet : -closingNet;

            allLines.Add(new TrialBalanceLine(
                row.AccountId,
                row.Code,
                row.Name,
                row.Kind,
                row.NormalBalance,
                row.AllowsPosting,
                row.IsActive,
                row.OpeningDebit,
                row.OpeningCredit,
                openingNet > 0m ? openingNet : 0m,
                openingNet < 0m ? -openingNet : 0m,
                row.PeriodDebit,
                row.PeriodCredit,
                closingDebit,
                closingCredit,
                closingNet > 0m ? closingNet : 0m,
                closingNet < 0m ? -closingNet : 0m,
                naturalClosing));
        }

        var ledgerTotals = SumLines(allLines);
        var isBalanced = ledgerTotals.OpeningDebit == ledgerTotals.OpeningCredit
            && ledgerTotals.PeriodDebit == ledgerTotals.PeriodCredit
            && ledgerTotals.ClosingDebit == ledgerTotals.ClosingCredit
            && ledgerTotals.OpeningDebtorBalance == ledgerTotals.OpeningCreditorBalance
            && ledgerTotals.ClosingDebtorBalance == ledgerTotals.ClosingCreditorBalance;

        var filteredLines = allLines
            .Where(l => filter is null
                || l.Code.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || l.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Where(l => query.IncludeZeroAccounts
                || l.OpeningDebit != 0m || l.OpeningCredit != 0m
                || l.PeriodDebit != 0m || l.PeriodCredit != 0m)
            .ToList();

        var totals = SumLines(filteredLines);
        var reconciliation = new TrialBalanceReconciliation(
            entriesBeforeFromCount,
            entriesInPeriodCount,
            entriesBeforeFromCount + entriesInPeriodCount,
            ledgerTotals,
            isBalanced);

        return new TrialBalanceReport(
            query.From,
            query.To,
            filter,
            query.IncludeZeroAccounts,
            filteredLines,
            totals,
            reconciliation);
    }

    private static TrialBalanceTotals SumLines(IReadOnlyList<TrialBalanceLine> lines)
    {
        decimal openingDebit = 0m, openingCredit = 0m, openingDebtor = 0m, openingCreditor = 0m;
        decimal periodDebit = 0m, periodCredit = 0m;
        decimal closingDebit = 0m, closingCredit = 0m, closingDebtor = 0m, closingCreditor = 0m;

        foreach (var l in lines)
        {
            openingDebit += l.OpeningDebit;
            openingCredit += l.OpeningCredit;
            openingDebtor += l.OpeningDebtorBalance;
            openingCreditor += l.OpeningCreditorBalance;
            periodDebit += l.PeriodDebit;
            periodCredit += l.PeriodCredit;
            closingDebit += l.ClosingDebit;
            closingCredit += l.ClosingCredit;
            closingDebtor += l.ClosingDebtorBalance;
            closingCreditor += l.ClosingCreditorBalance;
        }

        return new TrialBalanceTotals(
            openingDebit, openingCredit, openingDebtor, openingCreditor,
            periodDebit, periodCredit,
            closingDebit, closingCredit, closingDebtor, closingCreditor);
    }

    private sealed record TrialBalanceSnapshotRow(
        Guid AccountId,
        string Code,
        string Name,
        string Kind,
        string NormalBalance,
        bool AllowsPosting,
        bool IsActive,
        decimal OpeningDebit,
        decimal OpeningCredit,
        decimal PeriodDebit,
        decimal PeriodCredit,
        int EntriesBeforeFromCount,
        int EntriesInPeriodCount);
}
