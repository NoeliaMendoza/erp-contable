using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ERP.Modules.Accounting.Services;

/// <summary>
/// Único camino para que otro módulo genere asientos (ACUERDO-02, ACC-03, ACC-04).
/// Garantiza partida doble, período abierto (<c>period_not_found</c> / <c>period_closed</c>), cuentas
/// válidas de la empresa activa, trazabilidad al documento origen e idempotencia por
/// <c>(tenant_id, idempotency_key)</c>. No hace commit propio: participa en la transacción del caso
/// de uso que la invoca y propaga las excepciones para que se revierta todo.
/// </summary>
/// <remarks>
/// Los reintentos se resuelven <b>antes</b> de validar cuentas o período: un asiento ya confirmado
/// se devuelve con su contenido original aunque el período se haya cerrado o una cuenta se haya
/// desactivado después; un conflicto de contenido sigue devolviendo 409.
/// </remarks>
public sealed class AccountingPostingService(
    AccountingDbContext db,
    ITenantContext tenant,
    TimeProvider clock,
    SharedTenantTransactionContext sharedTransaction,
    IAccountingPeriodService periods,
    IPostingAccountMap postingAccounts)
    : IAccountingPostingService
{
    private const string FullReversal = "reversal";
    private const string PartialReversal = "partial-reversal";
    private const string Savepoint = "accounting_posting";
    private const string IdempotencyIndex = "ix_journal_entries_tenant_id_idempotency_key";

    /// <summary>Línea ya validada y con el código de cuenta normalizado.</summary>
    private sealed record NormalizedLine(string AccountCode, decimal Debit, decimal Credit, string? Memo, Guid? CostCenterId);

    /// <summary>Asiento existente con sus líneas, para comparar el contenido de un reintento.</summary>
    private sealed record StoredEntry(JournalEntryEntity Entry, IReadOnlyList<NormalizedLine> Lines);

    public Task<PostingResult> PostAsync(PostingRequest request, CancellationToken cancellationToken)
    {
        if ((request.SourceModule?.Trim(), request.SourceDocumentType?.Trim()) is
            ("accounting", FullReversal or PartialReversal) or ("inventory", "adjustment"))
        {
            throw new DomainException("posting_source_invalid", "Use el contrato de contabilización específico para este origen.");
        }

        return db.InTenantTransactionAsync(sharedTransaction, ct => PostCoreAsync(request, ct), cancellationToken);
    }

    public Task<PostingResult> PostInventoryAdjustmentAsync(Guid adjustmentId, DateOnly date, string reason,
        string offsetAccountCode, decimal amount, bool isIncrease, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            var key = $"inventory:adjustment:{adjustmentId:D}";
            var known = await FindByKeyAsync(key, ct);
            var inventoryCode = known is null
                ? await ResolveAdjustmentInventoryAccountAsync(date, ct)
                : known.Lines[0].AccountCode;
            var offsetCode = NormalizeCode(offsetAccountCode);
            if (string.Equals(inventoryCode, offsetCode, StringComparison.Ordinal))
            {
                throw new DomainException("inventory_adjustment_same_account",
                    "La contrapartida debe ser distinta de la cuenta de inventario.");
            }

            var request = new PostingRequest(key, "inventory", "adjustment", adjustmentId, date, reason,
            [
                new PostingLine(inventoryCode, isIncrease ? amount : 0m, isIncrease ? 0m : amount),
                new PostingLine(offsetCode, isIncrease ? 0m : amount, isIncrease ? amount : 0m),
            ]);
            return await PostCoreAsync(request, ct);
        }, cancellationToken);

    private async Task<string> ResolveAdjustmentInventoryAccountAsync(DateOnly date, CancellationToken ct)
    {
        await periods.RequireOpenForPostingAsync(date, ct);
        var accounts = await postingAccounts.ResolveAsync([PostingAccountFunction.Inventory], ct);
        return accounts[PostingAccountFunction.Inventory];
    }

    public Task ValidateZeroSaleReturnAsync(Guid journalEntryId, DateOnly date, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(sharedTransaction, async ct =>
        {
            await LockReversalsAsync(journalEntryId, ct);
            if (await db.JournalEntries.AnyAsync(e => e.SourceModule == "accounting"
                && e.SourceDocumentType == FullReversal && e.SourceDocumentId == journalEntryId, ct))
            {
                throw new ConflictException("journal_already_reversed", "El asiento original ya tiene un reverso.");
            }

            await periods.RequireOpenForPostingAsync(date, ct);
            return true;
        }, cancellationToken);

    /// <summary>Crea un asiento inverso completo enlazado al asiento original.</summary>
    public Task<PostingResult> ReverseAsync(Guid journalEntryId, DateOnly reversalDate, string reason, string idempotencyKey, CancellationToken cancellationToken)
        => db.InTenantTransactionAsync(sharedTransaction,
            ct => ReverseCoreAsync(journalEntryId, reversalDate, reason, idempotencyKey, null, null, ct), cancellationToken);

    public Task<PostingResult> PostPurchaseReturnAsync(Guid journalEntryId, DateOnly date, string reason,
        Guid correctionId, decimal amount, CancellationToken cancellationToken)
    {
        if (correctionId == Guid.Empty || amount <= 0m || !AccountingMoney.HasValidScale(amount))
        {
            throw new DomainException("purchase_return_amount_invalid", "La devolución debe tener un importe positivo en centavos.");
        }

        return db.InTenantTransactionAsync(sharedTransaction,
            ct => ReverseCoreAsync(journalEntryId, date, reason, $"purchases:return:{correctionId:D}", amount, null, ct), cancellationToken);
    }

    public Task<PostingResult> PostSaleReturnAsync(Guid journalEntryId, DateOnly date, string reason,
        Guid correctionId, SaleReturnPostingAmounts amounts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(amounts);
        var components = new[] { amounts.Subtotal, amounts.Tax, amounts.StockCost };
        if (correctionId == Guid.Empty || components.Any(a => a < 0m || !AccountingMoney.HasValidScale(a))
            || components.All(a => a == 0m))
        {
            throw new DomainException("sale_return_amount_invalid", "El asiento requiere importes válidos y al menos un componente positivo.");
        }

        return db.InTenantTransactionAsync(sharedTransaction,
            ct => ReverseCoreAsync(journalEntryId, date, reason, $"sales:return:{correctionId:D}", null, amounts, ct), cancellationToken);
    }

    private async Task<PostingResult> ReverseCoreAsync(Guid journalEntryId, DateOnly date, string reason, string key,
        decimal? partialAmount, SaleReturnPostingAmounts? saleAmounts, CancellationToken ct)
    {
        const string module = "accounting";
        var documentType = partialAmount.HasValue || saleAmounts is not null ? PartialReversal : FullReversal;
        var tenantId = tenant.RequireTenantId();

        // Solo puede confirmarse un reverso total por asiento, incluso con claves distintas.
        await LockReversalsAsync(journalEntryId, ct);
        var original = await db.JournalEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == journalEntryId, ct)
            ?? throw new NotFoundException("Asiento", journalEntryId);
        if (original.SourceModule == module && original.SourceDocumentType is FullReversal or PartialReversal)
        {
            throw new DomainException("journal_reversal_of_reversal", "El asiento indicado ya es un reverso.");
        }

        var originalLines = await db.JournalLines.AsNoTracking().Where(l => l.JournalEntryId == original.Id)
            .OrderBy(l => l.LineNumber).ToListAsync(ct);
        if (partialAmount.HasValue && (original.SourceModule != "purchases" || original.SourceDocumentType != "receipt"
                || originalLines.Count != 2 || originalLines.Select(l => l.AccountId).Distinct().Count() != 2))
        {
            throw new DomainException("purchase_return_history_missing",
                "El asiento original no corresponde a una recepción al contado con dos cuentas distintas.");
        }

        var saleComponents = saleAmounts is null ? null : GetSaleReturnComponents(original, originalLines, saleAmounts);
        var historicalLines = originalLines.Select(l => new
        {
            Original = l,
            Amount = saleComponents is null ? partialAmount ?? l.Debit + l.Credit : saleComponents[l.Memo!],
        }).Where(l => l.Amount > 0m).ToList();
        var request = new PostingRequest(key, module, documentType, original.Id, date, reason,
            historicalLines.Select(l => new PostingLine(l.Original.AccountCode,
                l.Original.Credit > 0m ? l.Amount : 0m,
                l.Original.Debit > 0m ? l.Amount : 0m, l.Original.Memo, l.Original.CostCenterId)).ToList());
        var lines = Normalize(request);
        if (await FindByKeyAsync(key, ct) is { } known)
        {
            return Reconcile(known, request, lines);
        }

        var corrections = db.JournalEntries.AsNoTracking().Where(e => e.SourceModule == module && e.SourceDocumentId == original.Id);
        if (await corrections.AnyAsync(e => e.SourceDocumentType == FullReversal, ct))
        {
            throw new ConflictException("journal_already_reversed", "El asiento original ya tiene un reverso.");
        }

        var partials = corrections.Where(e => e.SourceDocumentType == PartialReversal);
        if (partialAmount is { } amount)
        {
            var compensated = await db.JournalLines.Where(l => partials.Any(e => e.Id == l.JournalEntryId)).SumAsync(l => l.Debit, ct);
            if (compensated + amount > originalLines.Sum(l => l.Debit))
            {
                throw new DomainException("purchase_return_amount_exceeded", "El importe supera el saldo contable pendiente de devolver.");
            }
        }
        else if (saleComponents is not null)
        {
            var previouslyReturned = await db.JournalLines.AsNoTracking()
                .Where(l => partials.Any(e => e.Id == l.JournalEntryId))
                .GroupBy(l => l.Memo).Select(g => new { Memo = g.Key, Amount = g.Sum(l => l.Debit + l.Credit) })
                .ToListAsync(ct);
            var used = previouslyReturned.Where(l => l.Memo is not null).ToDictionary(l => l.Memo!, l => l.Amount);
            if (historicalLines.Any(l => used.GetValueOrDefault(l.Original.Memo!) + l.Amount > l.Original.Debit + l.Original.Credit))
            {
                throw new DomainException("sale_return_amount_exceeded", "Un componente supera el saldo contable pendiente.");
            }
        }
        else if (await partials.AnyAsync(ct))
        {
            throw new ConflictException("journal_has_partial_reversals", "El asiento ya tiene devoluciones parciales. Corrija solamente el saldo pendiente.");
        }

        if (date < original.AccountingDate)
        {
            throw new DomainException("journal_reversal_date_invalid", "La fecha del reverso no puede ser anterior a la del asiento original.");
        }

        await periods.RequireOpenForPostingAsync(date, ct);
        await BudgetMonthLock.AcquireAsync(db, tenantId, date, false, ct);
        var reversal = JournalEntryEntity.Create(tenantId, Guid.CreateVersion7(), date, reason.Trim(), key.Trim(),
            module, documentType, original.Id, clock.GetUtcNow());
        db.JournalEntries.Add(reversal);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            db.JournalLines.Add(JournalEntryLineEntity.Create(tenantId, reversal.Id, i + 1,
                historicalLines[i].Original.AccountId, line.AccountCode, line.Debit, line.Credit, line.Memo, line.CostCenterId));
        }

        return await SaveAsync(reversal, request, lines, ct);
    }

    private Task<int> LockReversalsAsync(Guid journalEntryId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"accounting_reversal:{tenant.RequireTenantId():D}:{journalEntryId:D}"}, 0))", ct);

    private static Dictionary<string, decimal> GetSaleReturnComponents(JournalEntryEntity original,
        List<JournalEntryLineEntity> lines, SaleReturnPostingAmounts amounts)
    {
        const string cash = "Caja por venta al contado";
        const string receivablePrefix = "Cuenta por cobrar ";
        const string income = "Ingresos de venta";
        const string vat = "IVA calculado";
        const string cost = "Costo de mercancía vendida";
        const string stock = "Salida de inventario";
        var debitLines = lines.Where(line => line.Memo == cash
            || line.Memo?.StartsWith(receivablePrefix, StringComparison.Ordinal) == true).ToList();
        if (debitLines.Count != 1)
            throw new DomainException("sale_return_history_missing", "El asiento debe identificar una sola cuenta de cobro de la venta.");

        var debitMemo = debitLines[0].Memo!;
        var components = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            [debitMemo] = amounts.Subtotal + amounts.Tax,
            [income] = amounts.Subtotal,
            [vat] = amounts.Tax,
            [cost] = amounts.StockCost,
            [stock] = amounts.StockCost,
        };

        var memos = lines.Where(l => l.Memo is not null).Select(l => l.Memo!).ToHashSet(StringComparer.Ordinal);
        var debitMemos = new HashSet<string>(StringComparer.Ordinal) { debitMemo, cost };
        if (original.SourceModule != "sales" || original.SourceDocumentType != "sale"
            || memos.Count != lines.Count || lines.Any(l => !components.ContainsKey(l.Memo!)
                || (debitMemos.Contains(l.Memo!) ? l.Debit <= 0m : l.Credit <= 0m))
            || components.Any(c => c.Value > 0m && !memos.Contains(c.Key)))
        {
            throw new DomainException("sale_return_history_missing", "El asiento original no contiene componentes de venta verificables.");
        }

        return components;
    }

    private async Task<PostingResult> PostCoreAsync(PostingRequest request, CancellationToken ct)
    {
        var tenantId = tenant.RequireTenantId();
        var lines = Normalize(request);

        // El reintento se resuelve antes de validar período o cuentas: un asiento ya confirmado se
        // devuelve aunque después se cierre el período o se desactive una cuenta, pero eso no
        // autoriza un asiento nuevo.
        if (await FindByKeyAsync(request.IdempotencyKey, ct) is { } known)
        {
            return Reconcile(known, request, lines);
        }

        // Solo para un asiento nuevo: exige período abierto para AccountingDate bajo bloqueo
        // compartido dentro de la misma conexión y transacción.
        await periods.RequireOpenForPostingAsync(request.AccountingDate, ct);
        await BudgetMonthLock.AcquireAsync(db, tenantId, request.AccountingDate, false, ct);

        var accounts = await ResolveAccountsAsync(lines, ct);
        await ValidateCentersAsync(request.SourceModule.Trim(), lines, ct);
        var entry = JournalEntryEntity.Create(tenantId, Guid.CreateVersion7(), request.AccountingDate,
            request.Description.Trim(), request.IdempotencyKey.Trim(), request.SourceModule.Trim(),
            request.SourceDocumentType.Trim(), request.SourceDocumentId, clock.GetUtcNow());

        db.JournalEntries.Add(entry);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            db.JournalLines.Add(JournalEntryLineEntity.Create(tenantId, entry.Id, index + 1,
                accounts[line.AccountCode], line.AccountCode, line.Debit, line.Credit, line.Memo, line.CostCenterId));
        }

        return await SaveAsync(entry, request, lines, ct);
    }

    /// <summary>
    /// Guarda dentro de un savepoint: si otra solicitud simultánea gana la restricción única, la
    /// colisión no deja la transacción abortada y el reintento se resuelve leyendo el asiento ganador.
    /// </summary>
    private async Task<PostingResult> SaveAsync(JournalEntryEntity entry, PostingRequest request,
        IReadOnlyList<NormalizedLine> lines, CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("La contabilización requiere una transacción activa para el contexto de empresa.");

        await transaction.CreateSavepointAsync(Savepoint, ct);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.ReleaseSavepointAsync(Savepoint, ct);
            return new PostingResult(entry.Id, false);
        }
        catch (DbUpdateException ex) when (IsIdempotencyCollision(ex))
        {
            await transaction.RollbackToSavepointAsync(Savepoint, ct);
            Forget(entry);

            var winner = await FindByKeyAsync(request.IdempotencyKey, ct)
                ?? throw new ConflictException("posting_idempotency_conflict",
                    "La clave de idempotencia ya está en uso en esta empresa.");
            return Reconcile(winner, request, lines);
        }
    }

    private static bool IsIdempotencyCollision(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: IdempotencyIndex,
        };

    /// <summary>Descarta el asiento perdedor del rastreador para no reintentar su inserción.</summary>
    private void Forget(JournalEntryEntity entry)
    {
        foreach (var tracked in db.ChangeTracker.Entries<JournalEntryLineEntity>()
            .Where(e => e.Entity.JournalEntryId == entry.Id).ToList())
        {
            tracked.State = EntityState.Detached;
        }

        db.Entry(entry).State = EntityState.Detached;
    }

    private async Task<StoredEntry?> FindByKeyAsync(string idempotencyKey, CancellationToken ct)
    {
        var key = idempotencyKey.Trim();
        var entry = await db.JournalEntries.AsNoTracking().SingleOrDefaultAsync(e => e.IdempotencyKey == key, ct);
        if (entry is null)
        {
            return null;
        }

        var lines = await db.JournalLines.AsNoTracking()
            .Where(l => l.JournalEntryId == entry.Id)
            .OrderBy(l => l.LineNumber)
            .Select(l => new NormalizedLine(l.AccountCode, l.Debit, l.Credit, l.Memo, l.CostCenterId))
            .ToListAsync(ct);
        return new StoredEntry(entry, lines);
    }

    /// <summary>
    /// Misma clave y mismo contenido devuelve el asiento original sin crear otro; misma clave con
    /// contenido distinto es conflicto 409 y nunca sobrescribe lo ya contabilizado.
    /// </summary>
    private static PostingResult Reconcile(StoredEntry stored, PostingRequest request, IReadOnlyList<NormalizedLine> lines)
    {
        var sameHeader = string.Equals(stored.Entry.SourceModule, request.SourceModule.Trim(), StringComparison.Ordinal)
            && string.Equals(stored.Entry.SourceDocumentType, request.SourceDocumentType.Trim(), StringComparison.Ordinal)
            && stored.Entry.SourceDocumentId == request.SourceDocumentId
            && stored.Entry.AccountingDate == request.AccountingDate
            && string.Equals(stored.Entry.Description, request.Description.Trim(), StringComparison.Ordinal);

        if (sameHeader && stored.Lines.SequenceEqual(lines))
        {
            return new PostingResult(stored.Entry.Id, true);
        }

        throw new ConflictException("posting_idempotency_conflict",
            $"La clave '{request.IdempotencyKey.Trim()}' ya identifica un asiento con otro contenido en esta empresa.");
    }

    /// <summary>
    /// Resuelve cada código contra el plan de la empresa activa. Debe existir, estar activa y admitir
    /// movimientos; cualquier otro caso se rechaza sin revelar datos de otra empresa.
    /// </summary>
    private async Task<Dictionary<string, Guid>> ResolveAccountsAsync(IReadOnlyList<NormalizedLine> lines, CancellationToken ct)
    {
        var codes = lines.Select(l => l.AccountCode).Distinct(StringComparer.Ordinal).ToArray();
        var usable = await db.Accounts.AsNoTracking()
            .Where(a => codes.Contains(a.Code) && a.IsActive && a.AllowsPosting)
            .Select(a => new { a.Code, a.Id })
            .ToDictionaryAsync(a => a.Code, a => a.Id, StringComparer.Ordinal, ct);

        var unavailable = codes.Where(code => !usable.ContainsKey(code)).ToArray();
        return unavailable.Length == 0
            ? usable
            : throw new DomainException("posting_account_not_available",
                $"Estas cuentas no existen en el plan de la empresa activa, están inactivas o no admiten movimientos: {string.Join(", ", unavailable)}.");
    }

    private static List<NormalizedLine> Normalize(PostingRequest request)
    {
        if (IsBlankOrTooLong(request.IdempotencyKey, JournalEntryEntity.IdempotencyKeyMaxLength)
            || IsBlankOrTooLong(request.SourceModule, JournalEntryEntity.SourceMaxLength)
            || IsBlankOrTooLong(request.SourceDocumentType, JournalEntryEntity.SourceMaxLength)
            || request.SourceDocumentId == Guid.Empty)
        {
            throw new DomainException("posting_source_invalid",
                "La contabilización requiere clave de idempotencia, módulo, tipo y documento de origen válidos.");
        }

        if (IsBlankOrTooLong(request.Description, JournalEntryEntity.DescriptionMaxLength))
        {
            throw new DomainException("journal_description_required",
                $"El asiento requiere una descripción de 1 a {JournalEntryEntity.DescriptionMaxLength} caracteres.");
        }

        if (request.Lines is not { Count: >= 2 })
        {
            throw new DomainException("journal_min_lines", "Un asiento requiere al menos dos líneas.");
        }

        var lines = new List<NormalizedLine>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            if (line.Debit < 0 || line.Credit < 0)
            {
                throw new DomainException("journal_line_negative", "Debe y haber no pueden ser negativos.");
            }

            if ((line.Debit > 0) == (line.Credit > 0))
            {
                throw new DomainException("journal_line_side",
                    "Cada línea debe tener importe en debe o en haber, no en ambos ni en ninguno.");
            }

            if (!AccountingMoney.HasValidScale(line.Debit) || !AccountingMoney.HasValidScale(line.Credit))
            {
                throw new DomainException("journal_line_scale",
                    $"Los importes admiten como máximo {AccountingMoney.Scale} decimales.");
            }

            if (line.CostCenterId == Guid.Empty)
            {
                throw new DomainException("posting_cost_center_not_available", "El centro debe ser válido o no estar asignado.");
            }

            lines.Add(new NormalizedLine(NormalizeCode(line.AccountCode), line.Debit, line.Credit, Clean(line.Memo), line.CostCenterId));
        }

        var debit = lines.Sum(l => l.Debit);
        var credit = lines.Sum(l => l.Credit);
        if (debit != credit || debit <= 0)
        {
            throw new DomainException("journal_unbalanced",
                $"Partida doble incumplida: debe {debit:0.00} ≠ haber {credit:0.00}.");
        }

        return lines;
    }

    private async Task ValidateCentersAsync(string sourceModule, IReadOnlyList<NormalizedLine> lines, CancellationToken ct)
    {
        var assigned = lines.Where(l => l.CostCenterId.HasValue).ToList();
        if (assigned.Count == 0)
        {
            return;
        }

        if (sourceModule == "inventory")
        {
            throw new DomainException("posting_cost_center_account_invalid", "Los movimientos de inventario no admiten centro de costos.");
        }

        var codes = assigned.Select(l => l.AccountCode).Distinct(StringComparer.Ordinal).ToArray();
        var accounts = await db.Accounts.FromSqlInterpolated($"SELECT * FROM accounting.accounts WHERE code = ANY({codes}) ORDER BY id FOR SHARE")
            .AsNoTracking().ToListAsync(ct);
        if (accounts.Count != codes.Length || accounts.Any(a => !a.IsActive || !a.AllowsPosting
            || a.Kind is not (AccountKind.Income or AccountKind.Expense)))
        {
            throw new DomainException("posting_cost_center_account_invalid", "Solo las líneas de ingresos y costos/gastos admiten centro; bancos, IVA e inventario quedan sin centro.");
        }

        var ids = assigned.Select(l => l.CostCenterId!.Value).Distinct().ToArray();
        var centers = await db.CostCenters.FromSqlInterpolated($"SELECT * FROM accounting.cost_centers WHERE id = ANY({ids}) ORDER BY id FOR SHARE")
            .AsNoTracking().ToListAsync(ct);
        if (centers.Count != ids.Length || centers.Any(c => !c.IsActive))
        {
            throw new DomainException("posting_cost_center_not_available", "El centro no existe en esta empresa o está desactivado.");
        }
    }

    /// <summary>
    /// Normaliza el código igual que ACC-01. Un código con formato imposible en el plan (por ejemplo
    /// un nombre de cuenta con espacios) se trata como cuenta no disponible, sin revelar el plan.
    /// </summary>
    private static string NormalizeCode(string accountCode)
    {
        try
        {
            return Account.NormalizeCode(accountCode);
        }
        catch (DomainException)
        {
            throw new DomainException("posting_account_not_available",
                $"'{accountCode}' no es un código de cuenta del plan de la empresa activa.");
        }
    }

    private static string? Clean(string? memo) => string.IsNullOrWhiteSpace(memo) ? null : memo.Trim();

    private static bool IsBlankOrTooLong(string? value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Length > maxLength;
}
