using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

/// <summary>
/// Libro mayor por cuenta y rango inclusivo de fechas (<c>[From, To]</c>) para la empresa activa (#55).
/// Ejecuta una única consulta SQL con orden cronológico determinista (<c>accounting_date, posted_at_utc,
/// journal_entry_id, line_number</c>) y función de ventana para que el saldo acumulado de cada página
/// coincida exactamente con el mayor completo y con el balance de comprobación.
/// </summary>
public sealed class GeneralLedgerService(
    AccountingDbContext db,
    SharedTenantTransactionContext sharedTransaction) : IGeneralLedgerService
{
    public Task<GeneralLedgerReport> GetAsync(GeneralLedgerQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.AccountId == Guid.Empty)
        {
            throw new NotFoundException("Cuenta", query.AccountId);
        }

        if (query.From > query.To)
        {
            throw new DomainException("general_ledger_date_range_invalid",
                "La fecha inicial no puede ser posterior a la final.");
        }

        return db.InRepeatableSnapshotAsync(sharedTransaction, ct => ComputeAsync(query, ct), cancellationToken);
    }

    public Task<PagedResult<LedgerMatchLine>> FindMatchingLinesAsync(LedgerMatchQuery query, PageRequest page, CancellationToken ct) =>
        db.InRepeatableSnapshotAsync(sharedTransaction, async token =>
        {
            const int tolerance = 7;
            var start = DateOnly.FromDayNumber(Math.Max(0, query.Date.DayNumber - tolerance));
            var end = DateOnly.FromDayNumber(Math.Min(DateOnly.MaxValue.DayNumber, query.Date.DayNumber + tolerance));
            var reference = "%" + query.Reference.Replace("!", "!!", StringComparison.Ordinal)
                .Replace("%", "!%", StringComparison.Ordinal).Replace("_", "!_", StringComparison.Ordinal) + "%";
            var lines = from line in db.JournalLines.AsNoTracking()
                        join entry in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals entry.Id
                        join account in db.Accounts.AsNoTracking() on line.AccountId equals account.Id
                        where account.Code == query.AccountCode && entry.Status == JournalEntryStatus.Posted
                            && entry.AccountingDate >= start && entry.AccountingDate <= end
                            && line.Debit - line.Credit == query.Amount
                            && (entry.SourceModule != query.ExcludedSourceModule || entry.SourceDocumentType != query.ExcludedSourceType)
                        select new { Entry = entry, Line = line, account.Code };
            var total = await lines.CountAsync(token);
            var items = await lines
                .OrderByDescending(row => EF.Functions.ILike(row.Entry.Description, reference, "!")
                    || (row.Line.Memo != null && EF.Functions.ILike(row.Line.Memo, reference, "!")))
                .ThenBy(row => Math.Abs(row.Entry.AccountingDate.DayNumber - query.Date.DayNumber))
                .ThenBy(row => row.Entry.Id).ThenBy(row => row.Line.LineNumber)
                .Skip(page.Skip).Take(page.SafePageSize)
                .Select(row => new LedgerMatchLine(row.Entry.Id, row.Line.LineNumber, row.Entry.AccountingDate,
                    row.Line.Debit - row.Line.Credit, row.Entry.Description, row.Line.Memo, row.Entry.SourceModule,
                    row.Entry.SourceDocumentType, row.Entry.SourceDocumentId, row.Code)).ToListAsync(token);
            return new PagedResult<LedgerMatchLine>(items, total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<LedgerMatchLine?> FindPostedLineAsync(Guid journalEntryId, int lineNumber, string? accountCode, CancellationToken ct) =>
        db.InTenantTransactionAsync(sharedTransaction, token =>
            (from line in db.JournalLines.AsNoTracking()
             join entry in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals entry.Id
             join account in db.Accounts.AsNoTracking() on line.AccountId equals account.Id
             where entry.Id == journalEntryId && line.LineNumber == lineNumber && (accountCode == null || account.Code == accountCode)
                 && entry.Status == JournalEntryStatus.Posted
             select new LedgerMatchLine(entry.Id, line.LineNumber, entry.AccountingDate, line.Debit - line.Credit,
                 entry.Description, line.Memo, entry.SourceModule, entry.SourceDocumentType, entry.SourceDocumentId, account.Code))
            .SingleOrDefaultAsync(token), ct);

    private async Task<GeneralLedgerReport> ComputeAsync(GeneralLedgerQuery query, CancellationToken ct)
    {
        var page = new PageRequest(query.Page, query.PageSize);
        var draftStatus = (int)JournalEntryStatus.Draft;

        var rows = await db.Database
            .SqlQuery<GeneralLedgerSnapshotRow>($"""
                WITH acct AS (
                    SELECT a.id, a.code, a.name, a.kind, a.normal_balance, a.allows_posting, a.is_active
                    FROM accounting.accounts a
                    WHERE a.id = {query.AccountId}
                ),
                totals AS (
                    SELECT
                        COALESCE(SUM(CASE WHEN e.accounting_date < {query.From} THEN l.debit ELSE 0 END), 0)::numeric(18,2) AS opening_debit,
                        COALESCE(SUM(CASE WHEN e.accounting_date < {query.From} THEN l.credit ELSE 0 END), 0)::numeric(18,2) AS opening_credit,
                        COALESCE(SUM(CASE WHEN e.accounting_date >= {query.From} THEN l.debit ELSE 0 END), 0)::numeric(18,2) AS period_debit,
                        COALESCE(SUM(CASE WHEN e.accounting_date >= {query.From} THEN l.credit ELSE 0 END), 0)::numeric(18,2) AS period_credit,
                        COUNT(*) FILTER (WHERE e.accounting_date >= {query.From})::int AS total_count
                    FROM accounting.journal_entry_lines l
                    INNER JOIN accounting.journal_entries e ON e.id = l.journal_entry_id
                    WHERE l.account_id = {query.AccountId} AND e.status <> {draftStatus} AND e.accounting_date <= {query.To}
                ),
                ordered_lines AS (
                    SELECT
                        e.id AS journal_entry_id,
                        e.accounting_date,
                        e.posted_at_utc,
                        e.description,
                        e.status,
                        e.source_module,
                        e.source_document_type,
                        e.source_document_id,
                        l.line_number,
                        l.debit,
                        l.credit,
                        l.memo,
                        SUM(CASE WHEN a.normal_balance = 'Debit' THEN l.debit - l.credit ELSE l.credit - l.debit END)
                            OVER (
                                ORDER BY e.accounting_date, e.posted_at_utc, e.id, l.line_number
                                ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
                            )::numeric(18,2) AS cumulative_period_delta
                    FROM acct a
                    INNER JOIN accounting.journal_entry_lines l ON l.account_id = a.id
                    INNER JOIN accounting.journal_entries e ON e.id = l.journal_entry_id
                    WHERE e.status <> {draftStatus} AND e.accounting_date >= {query.From} AND e.accounting_date <= {query.To}
                ),
                paged_lines AS (
                    SELECT *
                    FROM ordered_lines
                    ORDER BY accounting_date, posted_at_utc, journal_entry_id, line_number
                    LIMIT {page.SafePageSize} OFFSET {page.Skip}
                )
                SELECT
                    a.id AS account_id,
                    a.code,
                    a.name,
                    a.kind,
                    a.normal_balance,
                    a.allows_posting,
                    a.is_active,
                    t.opening_debit,
                    t.opening_credit,
                    t.period_debit,
                    t.period_credit,
                    t.total_count,
                    p.journal_entry_id,
                    p.accounting_date,
                    p.posted_at_utc,
                    p.description,
                    p.status,
                    p.source_module,
                    p.source_document_type,
                    p.source_document_id,
                    p.line_number,
                    p.debit,
                    p.credit,
                    p.memo,
                    p.cumulative_period_delta
                FROM acct a
                CROSS JOIN totals t
                LEFT JOIN paged_lines p ON TRUE
                ORDER BY p.accounting_date, p.posted_at_utc, p.journal_entry_id, p.line_number
                """)
            .ToListAsync(ct);

        if (rows.Count == 0)
        {
            throw new NotFoundException("Cuenta", query.AccountId);
        }

        var head = rows[0];
        var isDebitNatural = head.NormalBalance == nameof(NormalBalance.Debit);
        var openingBalance = isDebitNatural
            ? head.OpeningDebit - head.OpeningCredit
            : head.OpeningCredit - head.OpeningDebit;
        var closingDebit = head.OpeningDebit + head.PeriodDebit;
        var closingCredit = head.OpeningCredit + head.PeriodCredit;
        var closingBalance = isDebitNatural
            ? closingDebit - closingCredit
            : closingCredit - closingDebit;

        var movements = rows
            .Where(r => r.JournalEntryId.HasValue)
            .Select(r => new GeneralLedgerMovement(
                r.JournalEntryId!.Value,
                r.AccountingDate!.Value,
                r.PostedAtUtc!.Value,
                r.Description!,
                ((JournalEntryStatus)r.Status!.Value).ToString(),
                r.SourceModule!,
                r.SourceDocumentType!,
                r.SourceDocumentId!.Value,
                r.LineNumber!.Value,
                r.Debit!.Value,
                r.Credit!.Value,
                r.Memo,
                openingBalance + r.CumulativePeriodDelta!.Value))
            .ToList();

        return new GeneralLedgerReport(
            head.AccountId,
            head.Code,
            head.Name,
            head.Kind,
            head.NormalBalance,
            head.AllowsPosting,
            head.IsActive,
            query.From,
            query.To,
            head.OpeningDebit,
            head.OpeningCredit,
            openingBalance,
            head.PeriodDebit,
            head.PeriodCredit,
            closingDebit,
            closingCredit,
            closingBalance,
            new PagedResult<GeneralLedgerMovement>(movements, head.TotalCount, page.SafePage, page.SafePageSize));
    }

    private sealed record GeneralLedgerSnapshotRow(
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
        int TotalCount,
        Guid? JournalEntryId,
        DateOnly? AccountingDate,
        DateTimeOffset? PostedAtUtc,
        string? Description,
        int? Status,
        string? SourceModule,
        string? SourceDocumentType,
        Guid? SourceDocumentId,
        int? LineNumber,
        decimal? Debit,
        decimal? Credit,
        string? Memo,
        decimal? CumulativePeriodDelta);
}
