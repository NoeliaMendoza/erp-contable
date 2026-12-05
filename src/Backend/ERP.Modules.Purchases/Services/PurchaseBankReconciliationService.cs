using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Purchases.Data;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Purchases.Services;

public sealed class PurchaseBankReconciliationService(
    PurchasesDbContext db, ITenantContext tenant, TimeProvider clock, ITrialBalanceService ledger, IPostingAccountMap postingAccounts,
    SharedTenantTransactionContext transaction, IAccountingPeriodService periods, IGeneralLedgerService generalLedger,
    IBankCollectionDirectory collections)
{
    private const string SalesModuleCode = "sales";
    private const string CollectionSource = "collection";
    private const int CollectionBankLineNumber = 1;

    public Task<PagedResult<BankCollectionInfo>> ListCollectionCandidatesAsync(Guid bankId, Guid movementId, PageRequest page,
        CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(transaction, async token =>
        {
            var movement = await db.BankMovements.AsNoTracking().SingleOrDefaultAsync(
                row => row.Id == movementId && row.BankAccountId == bankId, token)
                ?? throw new NotFoundException("Movimiento bancario", movementId);
            if (movement.Amount <= 0 || movement.ReconciledAtUtc.HasValue || movement.DiscardedAtUtc.HasValue)
                return new PagedResult<BankCollectionInfo>([], 0, page.SafePage, page.SafePageSize);

            const int tolerance = 7;
            var from = DateOnly.FromDayNumber(Math.Max(0, movement.Date.DayNumber - tolerance));
            var to = DateOnly.FromDayNumber(Math.Min(DateOnly.MaxValue.DayNumber, movement.Date.DayNumber + tolerance));
            var candidates = await collections.FindCandidatesAsync(bankId, movement.Amount, from, to, token);
            var journals = candidates.Select(row => (Guid?)row.JournalEntryId).ToArray();
            var matches = await db.BankMovements.Where(row => journals.Contains(row.JournalEntryId))
                .Select(row => row.JournalEntryId).ToListAsync(token);
            var used = matches.ToHashSet();
            var pending = candidates.Where(row => !used.Contains(row.JournalEntryId)).ToList();
            var items = pending.OrderByDescending(row => string.Equals(row.Reference, movement.Reference, StringComparison.OrdinalIgnoreCase))
                .ThenBy(row => Math.Abs(row.Date.DayNumber - movement.Date.DayNumber)).ThenBy(row => row.Id)
                .Skip(page.Skip).Take(page.SafePageSize).ToArray();
            return new PagedResult<BankCollectionInfo>(items, pending.Count, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<PagedResult<LedgerMatchLine>> ListJournalCandidatesAsync(Guid bankId, Guid movementId, PageRequest page, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(transaction, async token =>
        {
            var bank = await db.BankAccounts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == bankId, token)
                ?? throw new NotFoundException("Cuenta bancaria", bankId);
            var movement = await db.BankMovements.AsNoTracking().SingleOrDefaultAsync(
                row => row.Id == movementId && row.BankAccountId == bankId, token)
                ?? throw new NotFoundException("Movimiento bancario", movementId);
            if (movement.ReconciledAtUtc.HasValue || movement.DiscardedAtUtc.HasValue)
                return new PagedResult<LedgerMatchLine>([], 0, page.SafePage, page.SafePageSize);

            var query = new LedgerMatchQuery(bank.LedgerAccountCode, movement.Date, movement.Amount, movement.Reference,
                PurchasesModule.Module, "payment");
            return await generalLedger.FindMatchingLinesAsync(query, page, token);
        }, ct);

    public async Task<IReadOnlyList<TreasuryAccountBalanceResponse>> ListBalancesAsync(DateOnly asOf, CancellationToken ct)
    {
        var banks = await db.InTenantTransactionAsync(token => db.BankAccounts.AsNoTracking()
            .Where(bank => bank.IsActive).OrderBy(bank => bank.Name).ThenBy(bank => bank.Id).ToListAsync(token), ct);
        var assignments = await postingAccounts.GetAllAsync(ct);
        var cash = assignments.SingleOrDefault(assignment => assignment.Function == PostingAccountFunction.Cash);
        var report = await ledger.GetAsync(new TrialBalanceQuery(asOf, asOf, IncludeZeroAccounts: true), ct);
        var accounts = report.Lines.Where(line => line.IsActive && line.AllowsPosting)
            .ToDictionary(line => line.Code, StringComparer.Ordinal);
        var balances = new List<TreasuryAccountBalanceResponse>();
        if (cash is { IsUsable: true, AccountCode: { } code } && accounts.TryGetValue(code, out var cashLine)
            && !banks.Any(bank => bank.LedgerAccountCode == code))
            balances.Add(new TreasuryAccountBalanceResponse(null, cashLine.Name, code, ClosingBalance(cashLine)));

        foreach (var bank in banks)
        {
            if (accounts.TryGetValue(bank.LedgerAccountCode, out var line))
                balances.Add(new TreasuryAccountBalanceResponse(bank.Id, bank.Name, line.Code, ClosingBalance(line)));
        }
        return balances;
    }

    public async Task<BankReconciliationSummaryResponse> GetSummaryAsync(Guid bankId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from > to)
            throw new DomainException("bank_reconciliation_date_range_invalid", "La fecha inicial no puede ser posterior a la final.");

        var statement = await db.InTenantTransactionAsync(async token =>
        {
            var bank = await db.BankAccounts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == bankId, token)
                ?? throw new NotFoundException("Cuenta bancaria", bankId);
            var totals = await db.BankMovements.AsNoTracking()
                .Where(row => row.BankAccountId == bankId && row.Date >= from && row.Date <= to)
                .GroupBy(row => row.BankAccountId)
                .Select(rows => new
                {
                    Net = rows.Sum(row => row.Amount),
                    Reconciled = rows.Count(row => row.ReconciledAtUtc.HasValue),
                    Pending = rows.Count(row => !row.ReconciledAtUtc.HasValue && !row.DiscardedAtUtc.HasValue),
                    Discarded = rows.Count(row => row.DiscardedAtUtc.HasValue),
                }).SingleOrDefaultAsync(token);
            return (Code: bank.LedgerAccountCode, Net: totals?.Net ?? 0m,
                Reconciled: totals?.Reconciled ?? 0, Pending: totals?.Pending ?? 0, Discarded: totals?.Discarded ?? 0);
        }, ct);
        var report = await ledger.GetAsync(new TrialBalanceQuery(from, to, statement.Code, IncludeZeroAccounts: true), ct);
        var line = report.Lines.SingleOrDefault(row => row.Code == statement.Code)
            ?? throw new DomainException("bank_ledger_account_unavailable", "La cuenta contable del banco no existe en el plan de cuentas.");
        var ledgerNet = line.PeriodDebit - line.PeriodCredit;
        return new BankReconciliationSummaryResponse(from, to, line.Code, line.OpeningDebit - line.OpeningCredit,
            ClosingBalance(line), ledgerNet, statement.Net, statement.Net - ledgerNet, statement.Reconciled, statement.Pending,
            statement.Discarded);
    }

    private static decimal ClosingBalance(TrialBalanceLine line) => line.ClosingDebit - line.ClosingCredit;

    public Task<PagedResult<BankMovementResponse>> ListMovementsAsync(Guid bankId, bool reconciled, PageRequest page, CancellationToken ct,
        DateOnly? from = null, DateOnly? to = null, bool discarded = false) =>
        db.InSharedTenantTransactionAsync(transaction, async token =>
        {
            await RequireBankAsync(bankId, token);
            if (from.HasValue != to.HasValue || from > to)
                throw new DomainException("bank_reconciliation_date_range_invalid", "Indique un intervalo de fechas válido.");
            if (reconciled && discarded)
                throw new DomainException("bank_reconciliation_status_invalid", "Seleccione un solo estado de conciliación.");
            var query = db.BankMovements.AsNoTracking().Where(movement =>
                movement.BankAccountId == bankId && movement.ReconciledAtUtc.HasValue == reconciled
                && movement.DiscardedAtUtc.HasValue == discarded);
            if (from is { } start && to is { } end)
                query = query.Where(movement => movement.Date >= start && movement.Date <= end);
            var total = await query.CountAsync(token);
            var items = await query.OrderByDescending(movement => movement.Date).ThenBy(movement => movement.Id)
                .Skip(page.Skip).Take(page.SafePageSize)
                .Select(movement => new BankMovementResponse(movement.Id, movement.Date, movement.Reference, movement.Amount,
                    movement.Description, movement.PurchasePaymentId, movement.ReconciledAtUtc,
                    movement.DiscardReason, movement.DiscardedAtUtc, movement.JournalEntryId, movement.JournalLineNumber)).ToListAsync(token);
            var journalIds = items.Where(row => row.JournalEntryId.HasValue).Select(row => row.JournalEntryId!.Value).Distinct().ToArray();
            if (journalIds.Length > 0)
            {
                var linked = await collections.FindIdsByJournalAsync(journalIds, token);
                for (var i = 0; i < items.Count; i++)
                {
                    if (items[i].JournalEntryId is { } journalId && linked.TryGetValue(journalId, out var collectionId))
                        items[i] = items[i] with { CollectionId = collectionId };
                }
            }
            return new PagedResult<BankMovementResponse>(items, total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<PagedResult<PendingBankPaymentResponse>> ListPendingPaymentsAsync(Guid bankId, PageRequest page, CancellationToken ct,
        Guid? movementId = null) =>
        db.InTenantTransactionAsync(async token =>
        {
            await RequireBankAsync(bankId, token);
            var query = from payment in db.PurchasePayments.AsNoTracking()
                        join purchase in db.Purchases.AsNoTracking() on payment.PurchaseId equals purchase.Id
                        where payment.BankAccountId == bankId && payment.Method == PurchasePaymentMethod.BankTransfer
                            && !db.BankMovements.Any(movement => movement.PurchasePaymentId == payment.Id)
                        select new { Payment = payment, purchase.Number, purchase.SupplierName };
            var ordered = query.OrderByDescending(row => row.Payment.PaymentDate);
            if (movementId is { } id)
            {
                var movement = await db.BankMovements.AsNoTracking().SingleOrDefaultAsync(
                    row => row.Id == id && row.BankAccountId == bankId, token)
                    ?? throw new NotFoundException("Movimiento bancario", id);
                if (movement.Amount >= 0 || movement.ReconciledAtUtc.HasValue || movement.DiscardedAtUtc.HasValue)
                    return new PagedResult<PendingBankPaymentResponse>([], 0, page.SafePage, page.SafePageSize);

                const int dateTolerance = 7;
                var from = DateOnly.FromDayNumber(Math.Max(0, movement.Date.DayNumber - dateTolerance));
                var to = DateOnly.FromDayNumber(Math.Min(DateOnly.MaxValue.DayNumber, movement.Date.DayNumber + dateTolerance));
                var reference = movement.Reference.Replace("!", "!!", StringComparison.Ordinal)
                    .Replace("%", "!%", StringComparison.Ordinal).Replace("_", "!_", StringComparison.Ordinal);
                var amount = -movement.Amount;
                query = query.Where(row => row.Payment.Amount == amount
                    && row.Payment.PaymentDate >= from && row.Payment.PaymentDate <= to);
                ordered = query.OrderByDescending(row => row.Payment.Reference != null
                        && EF.Functions.ILike(row.Payment.Reference, reference, "!"))
                    .ThenBy(row => Math.Abs(row.Payment.PaymentDate.DayNumber - movement.Date.DayNumber));
            }

            var total = await query.CountAsync(token);
            var items = await ordered.ThenBy(row => row.Payment.Id)
                .Skip(page.Skip).Take(page.SafePageSize)
                .Select(row => new PendingBankPaymentResponse(row.Payment.Id, row.Payment.PurchaseId, row.Number, row.SupplierName,
                    row.Payment.PaymentDate, row.Payment.Amount, row.Payment.Reference)).ToListAsync(token);
            return new PagedResult<PendingBankPaymentResponse>(items, total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<BankMovementResponse> ReconcileAsync(Guid bankId, Guid movementId, Guid paymentId, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(transaction, async token =>
        {
            if (paymentId == Guid.Empty)
                throw new DomainException("bank_reconciliation_payment_required", "Seleccione el pago que desea conciliar.");

            var movement = await LockMovementAsync(bankId, movementId, token);
            if (movement.PurchasePaymentId == paymentId) return ToResponse(movement);
            RequirePendingMovement(movement);

            var payment = await db.PurchasePayments.AsNoTracking().SingleOrDefaultAsync(row => row.Id == paymentId, token)
                ?? throw new NotFoundException("Pago de compra", paymentId);
            if (await db.BankMovements.AnyAsync(row => row.PurchasePaymentId == paymentId, token))
                throw new ConflictException("bank_payment_already_reconciled", "El pago ya está conciliado con otro movimiento.");

            await RequireOpenDatesAsync(movement.Date, payment.PaymentDate, token);

            movement.Reconcile(payment, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(token);
            return ToResponse(movement);
        }, ct);

    public Task<BankMovementResponse> ReconcileJournalLineAsync(Guid bankId, Guid movementId,
        ReconcileBankJournalLineRequest request, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(transaction,
            token => ReconcileJournalLineCoreAsync(bankId, movementId, request, null, token), ct);

    public Task<BankMovementResponse> ReconcileCollectionAsync(Guid bankId, Guid movementId, Guid collectionId, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(transaction, async token =>
        {
            var collection = await collections.FindAsync(collectionId, token)
                ?? throw new NotFoundException("Cobro de cliente", collectionId);
            if (collection.BankAccountId != bankId)
                throw new NotFoundException("Cobro de cliente", collectionId);
            return await ReconcileJournalLineCoreAsync(bankId, movementId,
                new ReconcileBankJournalLineRequest(collection.JournalEntryId, CollectionBankLineNumber), collection, token);
        }, ct);

    private async Task<BankMovementResponse> ReconcileJournalLineCoreAsync(Guid bankId, Guid movementId,
        ReconcileBankJournalLineRequest request, BankCollectionInfo? collection, CancellationToken token)
    {
        if (request.JournalEntryId == Guid.Empty || request.LineNumber <= 0)
            throw new DomainException("bank_reconciliation_journal_line_required", "Seleccione una línea del asiento.");

        var movement = await LockMovementAsync(bankId, movementId, token);
        if (movement.JournalEntryId == request.JournalEntryId && movement.JournalLineNumber == request.LineNumber)
        {
            var replayedCollection = collection?.Id;
            if (replayedCollection is null)
            {
                var linked = await collections.FindIdsByJournalAsync([request.JournalEntryId], token);
                if (linked.TryGetValue(request.JournalEntryId, out var id)) replayedCollection = id;
            }
            return ToResponse(movement) with { CollectionId = replayedCollection };
        }
        RequirePendingMovement(movement);

        // Una cuenta contable puede estar vinculada a más de una cuenta bancaria.
        var lockKey = $"{tenant.RequireTenantId():D}|purchases:journal-line:{request.JournalEntryId:D}:{request.LineNumber}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", token);
        if (await db.BankMovements.AnyAsync(row => row.JournalEntryId == request.JournalEntryId
            && row.JournalLineNumber == request.LineNumber, token))
            throw new ConflictException("bank_journal_line_already_reconciled", "La línea del asiento ya está conciliada.");

        var accountCode = await db.BankAccounts.Where(bank => bank.Id == bankId)
            .Select(bank => bank.LedgerAccountCode).SingleAsync(token);
        var line = await generalLedger.FindPostedLineAsync(request.JournalEntryId, request.LineNumber, accountCode, token)
            ?? throw new NotFoundException("Línea de asiento bancario", request.JournalEntryId);
        if (line.Amount != movement.Amount || (line.SourceModule == PurchasesModule.Module && line.SourceDocumentType == "payment"))
            throw new DomainException("bank_reconciliation_journal_line_mismatch",
                "La línea debe coincidir con el importe y el sentido del movimiento. Los pagos de compra se concilian como transferencias.");

        if (line.SourceModule == SalesModuleCode && line.SourceDocumentType == CollectionSource)
        {
            collection ??= await collections.FindAsync(line.SourceDocumentId, token);
            if (collection is null || collection.Id != line.SourceDocumentId || collection.BankAccountId != bankId
                || collection.JournalEntryId != line.JournalEntryId || line.LineNumber != CollectionBankLineNumber
                || collection.Amount != movement.Amount)
                throw new DomainException("bank_reconciliation_collection_mismatch", "El cobro debe corresponder a la cuenta y al ingreso del extracto.");
        }
        else if (collection is not null)
            throw new DomainException("bank_reconciliation_collection_mismatch", "La línea no corresponde al asiento del cobro.");

        await RequireOpenDatesAsync(movement.Date, line.AccountingDate, token);
        movement.ReconcileJournalLine(line.JournalEntryId, line.LineNumber, clock.GetUtcNow(), tenant.UserId);
        await db.SaveChangesAsync(token);
        return ToResponse(movement) with { CollectionId = collection?.Id };
    }

    public Task<BankMovementResponse> DiscardAsync(Guid bankId, Guid movementId, string? reason, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(transaction, async token =>
        {
            var movement = await LockMovementAsync(bankId, movementId, token);
            reason = reason?.Trim();
            if (string.IsNullOrEmpty(reason) || reason.Length > PurchaseBankMovement.DiscardReasonMaxLength)
                throw new DomainException("bank_discard_reason_invalid", "Indique un motivo de hasta 250 caracteres.");
            if (movement.DiscardedAtUtc.HasValue)
            {
                if (movement.DiscardReason == reason) return ToResponse(movement);
                throw new ConflictException("bank_movement_discarded", "El movimiento ya fue descartado con otro motivo.");
            }
            if (movement.ReconciledAtUtc.HasValue)
                throw new ConflictException("bank_movement_already_reconciled", "El movimiento ya está conciliado.");

            await periods.RequireOpenForPostingAsync(movement.Date, token);
            movement.Discard(reason, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(token);
            return ToResponse(movement);
        }, ct);

    private async Task<PurchaseBankMovement> LockMovementAsync(Guid bankId, Guid movementId, CancellationToken ct)
    {
        var lockKey = $"{tenant.RequireTenantId():D}|purchases:bank-reconciliation:{bankId:D}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        return await db.BankMovements.SingleOrDefaultAsync(row => row.Id == movementId && row.BankAccountId == bankId, ct)
            ?? throw new NotFoundException("Movimiento bancario", movementId);
    }

    private async Task RequireOpenDatesAsync(DateOnly first, DateOnly second, CancellationToken ct)
    {
        if (first > second) (first, second) = (second, first);
        var period = await periods.RequireOpenForPostingAsync(first, ct);
        if (second > period.EndDate)
            await periods.RequireOpenForPostingAsync(second, ct);
    }

    private static void RequirePendingMovement(PurchaseBankMovement movement)
    {
        if (movement.DiscardedAtUtc.HasValue)
            throw new ConflictException("bank_movement_discarded", "El movimiento ya fue descartado.");
        if (movement.ReconciledAtUtc.HasValue)
            throw new ConflictException("bank_movement_already_reconciled", "El movimiento ya está conciliado.");
    }

    private async Task RequireBankAsync(Guid bankId, CancellationToken ct)
    {
        if (!await db.BankAccounts.AnyAsync(bank => bank.Id == bankId, ct))
            throw new NotFoundException("Cuenta bancaria", bankId);
    }

    private static BankMovementResponse ToResponse(PurchaseBankMovement movement) =>
        new(movement.Id, movement.Date, movement.Reference, movement.Amount, movement.Description,
            movement.PurchasePaymentId, movement.ReconciledAtUtc, movement.DiscardReason, movement.DiscardedAtUtc,
            movement.JournalEntryId, movement.JournalLineNumber);
}
