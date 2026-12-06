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

public sealed class PurchasePayablesService(
    PurchasesDbContext db,
    ITenantContext tenant,
    TimeProvider clock,
    SharedTenantTransactionContext sharedTransaction,
    IPostingAccountMap accounts,
    IAccountingPostingService accounting)
{
    private static readonly TimeZoneInfo Ecuador = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    private sealed class PendingDocument
    {
        public required Purchase Purchase { get; init; }
        public decimal Balance { get; init; }
    }

    public Task<SupplierStatementResponse> GetStatementAsync(Guid supplierId, DateOnly? asOf, PageRequest page, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var supplier = await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(s => s.Id == supplierId, token)
                ?? throw new NotFoundException("Proveedor", supplierId);
            var cutoff = asOf ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Ecuador).DateTime);
            // Clamp thresholds at the earliest supported date.
            var days30 = cutoff.AddDays(-Math.Min(cutoff.DayNumber, 30));
            var days60 = cutoff.AddDays(-Math.Min(cutoff.DayNumber, 60));
            var days90 = cutoff.AddDays(-Math.Min(cutoff.DayNumber, 90));
            var documents = CreditBalances(cutoff).Where(document => document.Purchase.SupplierId == supplierId);
            var summary = await documents.GroupBy(_ => 1).Select(group => new
            {
                Count = group.Count(),
                Credit = group.Sum(document => document.Purchase.TotalCost),
                Outstanding = group.Sum(document => document.Balance),
                Current = group.Sum(document => document.Purchase.DueDate >= cutoff ? document.Balance : 0m),
                Days1To30 = group.Sum(document => document.Purchase.DueDate < cutoff && document.Purchase.DueDate >= days30 ? document.Balance : 0m),
                Days31To60 = group.Sum(document => document.Purchase.DueDate < days30 && document.Purchase.DueDate >= days60 ? document.Balance : 0m),
                Days61To90 = group.Sum(document => document.Purchase.DueDate < days60 && document.Purchase.DueDate >= days90 ? document.Balance : 0m),
                Over90 = group.Sum(document => document.Purchase.DueDate < days90 ? document.Balance : 0m),
            }).SingleOrDefaultAsync(token);
            var items = await documents.OrderByDescending(document => document.Purchase.PurchaseDate)
                .ThenBy(document => document.Purchase.Id).Skip(page.Skip).Take(page.SafePageSize)
                .Select(document => new SupplierStatementDocument(document.Purchase.Id, document.Purchase.Number,
                    document.Purchase.PurchaseDate, document.Purchase.DueDate!.Value, document.Purchase.TotalCost,
                    document.Purchase.TotalCost - document.Balance, document.Balance))
                .ToListAsync(token);

            var credit = summary?.Credit ?? 0m;
            var outstanding = summary?.Outstanding ?? 0m;
            return new SupplierStatementResponse(supplier.Id, supplier.Name, cutoff, credit, credit - outstanding, outstanding,
                new PayablesAging(summary?.Current ?? 0m, summary?.Days1To30 ?? 0m, summary?.Days31To60 ?? 0m,
                    summary?.Days61To90 ?? 0m, summary?.Over90 ?? 0m),
                new PagedResult<SupplierStatementDocument>(items, summary?.Count ?? 0, page.SafePage, page.SafePageSize));
        }, ct);

    public Task<PagedResult<PayableDocumentResponse>> ListPendingAsync(PageRequest page, Guid? supplierId, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var query = PendingDocuments();
            if (supplierId is { } id)
                query = query.Where(document => document.Purchase.SupplierId == id);

            var total = await query.CountAsync(token);
            var items = await query.OrderBy(document => document.Purchase.DueDate).ThenBy(document => document.Purchase.Id)
                .Skip(page.Skip).Take(page.SafePageSize)
                .Select(document => new PayableDocumentResponse(document.Purchase.Id, document.Purchase.Number,
                    document.Purchase.SupplierId, document.Purchase.SupplierName, document.Purchase.PurchaseDate,
                    document.Purchase.DueDate!.Value, document.Purchase.TotalCost, document.Balance))
                .ToListAsync(token);
            return new PagedResult<PayableDocumentResponse>(items, total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<PagedResult<SupplierBalanceResponse>> ListBalancesAsync(PageRequest page, bool includeSettled, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var documents = includeSettled ? CreditBalances(null) : PendingDocuments();
            var balances = documents.GroupBy(document => document.Purchase.SupplierId)
                .Select(group => new
                {
                    SupplierId = group.Key,
                    Balance = group.Sum(document => document.Balance),
                    PendingDocuments = group.Count(document => document.Balance > 0m),
                });
            var query = from balance in balances
                        join supplier in db.Suppliers.AsNoTracking() on balance.SupplierId equals supplier.Id
                        select new { supplier.Id, supplier.Name, balance.Balance, balance.PendingDocuments };
            var total = await query.CountAsync(token);
            var items = await query.OrderBy(supplier => supplier.Name).ThenBy(supplier => supplier.Id)
                .Skip(page.Skip).Take(page.SafePageSize)
                .Select(supplier => new SupplierBalanceResponse(supplier.Id, supplier.Name, supplier.Balance, supplier.PendingDocuments))
                .ToListAsync(token);
            return new PagedResult<SupplierBalanceResponse>(items, total, page.SafePage, page.SafePageSize);
        }, ct);

    public Task<PurchasePaymentResponse> RegisterAsync(Guid purchaseId, RegisterPurchasePaymentRequest request, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            ValidatePayment(request);
            var details = PurchasePaymentDetails.Parse(request.Method, request.Reference, request.BankAccountId);
            var tenantId = tenant.RequireTenantId();
            await LockAsync($"{tenantId:D}|purchases:payment:{request.IdempotencyKey:D}", token);
            await LockAsync($"{tenantId:D}|purchases:receipt:{purchaseId:D}", token);

            var purchase = await db.Purchases.AsNoTracking().SingleOrDefaultAsync(p => p.Id == purchaseId, token)
                ?? throw new NotFoundException("Compra", purchaseId);

            var previous = await db.PurchasePayments.AsNoTracking()
                .SingleOrDefaultAsync(payment => payment.IdempotencyKey == request.IdempotencyKey, token);
            if (previous is not null)
                return Replay(previous, purchaseId, request, details);

            if (purchase.Status != PurchaseStatus.Confirmed || purchase.DueDate is null || purchase.PayableAccountCode is not { } payable)
                throw new DomainException("purchase_not_payable", "Solo se pueden pagar compras a crédito confirmadas.");

            var paid = await db.PurchasePayments.Where(payment => payment.PurchaseId == purchaseId)
                .SumAsync(payment => payment.Amount, token);
            var balance = purchase.TotalCost - paid;
            if (request.Amount > balance)
                throw new DomainException("purchase_payment_exceeds_balance", "El pago supera el saldo pendiente.");

            var now = clock.GetUtcNow();
            var date = request.PaymentDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Ecuador).DateTime);
            if (date < purchase.PurchaseDate)
                throw new DomainException("purchase_payment_date_invalid", "La fecha del pago no puede ser anterior a la compra.");

            var fundingAccount = await ResolveFundingAccountAsync(details, token);
            if (fundingAccount == payable)
                throw new DomainException("purchase_payment_accounts_invalid", "La cuenta de salida y Cuentas por pagar deben ser distintas.");

            var paymentId = Guid.CreateVersion7();
            var posting = await accounting.PostAsync(new PostingRequest(
                $"purchases:payment:{paymentId:D}", PurchasesModule.Module, "payment", paymentId, date,
                $"Pago de compra {purchase.Number}",
                [
                    new PostingLine(payable, request.Amount, 0m, "Pago a proveedor"),
                    new PostingLine(fundingAccount, 0m, request.Amount, details.BankAccountId.HasValue ? "Transferencia bancaria" : "Salida de caja"),
                ]), token);
            var payment = PurchasePayment.Create(paymentId, purchase, request.IdempotencyKey, date, request.Amount,
                balance - request.Amount, posting.JournalEntryId, now, tenant.UserId, details);
            db.PurchasePayments.Add(payment);
            await db.SaveChangesAsync(token);
            return ToResponse(payment);
        }, ct);

    private IQueryable<PendingDocument> PendingDocuments() => CreditBalances(null).Where(document => document.Balance > 0m);

    private IQueryable<PendingDocument> CreditBalances(DateOnly? cutoff) =>
        from purchase in db.Purchases.AsNoTracking()
        where purchase.Status == PurchaseStatus.Confirmed && purchase.DueDate != null
            && (cutoff == null || purchase.PurchaseDate <= cutoff)
        let paid = db.PurchasePayments.Where(payment => payment.TenantId == purchase.TenantId && payment.PurchaseId == purchase.Id
                && (cutoff == null || payment.PaymentDate <= cutoff))
            .Sum(payment => (decimal?)payment.Amount) ?? 0m
        select new PendingDocument { Purchase = purchase, Balance = purchase.TotalCost - paid };

    private async Task<string> ResolveFundingAccountAsync(PurchasePaymentDetails details, CancellationToken ct)
    {
        if (details.BankAccountId is not { } bankId)
        {
            var mapping = await accounts.ResolveAsync([PostingAccountFunction.Cash], ct);
            return mapping[PostingAccountFunction.Cash];
        }

        return await db.BankAccounts.Where(bank => bank.Id == bankId && bank.IsActive)
            .Select(bank => bank.LedgerAccountCode).SingleOrDefaultAsync(ct)
            ?? throw new DomainException("purchase_payment_bank_unavailable", "La cuenta bancaria no está disponible en la empresa activa.");
    }

    private static PurchasePaymentResponse Replay(PurchasePayment previous, Guid purchaseId, RegisterPurchasePaymentRequest request,
        PurchasePaymentDetails details)
    {
        if (previous.PurchaseId != purchaseId || previous.Amount != request.Amount
            || (request.PaymentDate is { } requested && previous.PaymentDate != requested)
            || previous.Method != details.Method || previous.BankAccountId != details.BankAccountId
            || previous.Reference != details.Reference)
            throw new ConflictException("purchase_payment_idempotency_conflict", "La clave de pago ya se usó con otros datos.");
        return ToResponse(previous);
    }

    private Task<int> LockAsync(string key, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

    private static void ValidatePayment(RegisterPurchasePaymentRequest request)
    {
        if (request.IdempotencyKey == Guid.Empty)
            throw new DomainException("purchase_payment_key_required", "El pago requiere una clave de idempotencia.");
        if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount)
            throw new DomainException("purchase_payment_amount_invalid", "El monto debe ser positivo y admite hasta dos decimales.");
    }

    private static PurchasePaymentResponse ToResponse(PurchasePayment payment) =>
        new(payment.Id, payment.PurchaseId, payment.PaymentDate, payment.Amount, payment.BalanceAfter, payment.JournalEntryId,
            payment.Method.ToString(), payment.BankAccountId, payment.Reference);
}
