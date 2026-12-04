using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Purchases.Data;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Purchases.Services;

public sealed class PurchaseBankReconciliationService(PurchasesDbContext db, ITenantContext tenant, TimeProvider clock)
{
    public Task<PagedResult<BankMovementResponse>> ListMovementsAsync(Guid bankId, bool reconciled, PageRequest page, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            await RequireBankAsync(bankId, token);
            var query = db.BankMovements.AsNoTracking().Where(movement =>
                movement.BankAccountId == bankId && movement.PurchasePaymentId.HasValue == reconciled);
            var total = await query.CountAsync(token);
            var items = await query.OrderByDescending(movement => movement.Date).ThenBy(movement => movement.Id)
                .Skip(page.Skip).Take(page.SafePageSize)
                .Select(movement => new BankMovementResponse(movement.Id, movement.Date, movement.Reference, movement.Amount,
                    movement.Description, movement.PurchasePaymentId, movement.ReconciledAtUtc)).ToListAsync(token);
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
                if (movement.Amount >= 0 || movement.PurchasePaymentId.HasValue)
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
        db.InTenantTransactionAsync(async token =>
        {
            if (paymentId == Guid.Empty)
                throw new DomainException("bank_reconciliation_payment_required", "Seleccione el pago que desea conciliar.");

            // Serializa asociaciones de la misma cuenta antes de comprobar si el pago está libre.
            var lockKey = $"{tenant.RequireTenantId():D}|purchases:bank-reconciliation:{bankId:D}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", token);
            var movement = await db.BankMovements.SingleOrDefaultAsync(row => row.Id == movementId && row.BankAccountId == bankId, token)
                ?? throw new NotFoundException("Movimiento bancario", movementId);
            if (movement.PurchasePaymentId == paymentId) return ToResponse(movement);
            if (movement.PurchasePaymentId is not null)
                throw new ConflictException("bank_movement_already_reconciled", "El movimiento ya está conciliado con otro pago.");

            var payment = await db.PurchasePayments.AsNoTracking().SingleOrDefaultAsync(row => row.Id == paymentId, token)
                ?? throw new NotFoundException("Pago de compra", paymentId);
            if (await db.BankMovements.AnyAsync(row => row.PurchasePaymentId == paymentId, token))
                throw new ConflictException("bank_payment_already_reconciled", "El pago ya está conciliado con otro movimiento.");

            movement.Reconcile(payment, clock.GetUtcNow(), tenant.UserId);
            await db.SaveChangesAsync(token);
            return ToResponse(movement);
        }, ct);

    private async Task RequireBankAsync(Guid bankId, CancellationToken ct)
    {
        if (!await db.BankAccounts.AnyAsync(bank => bank.Id == bankId, ct))
            throw new NotFoundException("Cuenta bancaria", bankId);
    }

    private static BankMovementResponse ToResponse(PurchaseBankMovement movement) =>
        new(movement.Id, movement.Date, movement.Reference, movement.Amount, movement.Description,
            movement.PurchasePaymentId, movement.ReconciledAtUtc);
}
