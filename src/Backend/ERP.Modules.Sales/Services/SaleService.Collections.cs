using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Sales.Dtos;
using ERP.Modules.Sales.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Sales.Services;

public sealed partial class SaleService
{
    public Task<SaleCollectionResponse> RegisterCollectionAsync(Guid saleId, RegisterSaleCollectionRequest request, CancellationToken ct)
    {
        var reference = request.Reference?.Trim();
        if (request.IdempotencyKey == Guid.Empty || request.BankAccountId == Guid.Empty || request.Date == default
            || request.Amount <= 0m || decimal.Round(request.Amount, 2) != request.Amount
            || string.IsNullOrEmpty(reference) || reference.Length > SaleCollection.ReferenceMaxLength)
            throw new DomainException("sale_collection_invalid", "Indique fecha, importe positivo con hasta dos decimales, banco y referencia.");

        return db.InSharedTenantTransactionAsync(sharedTransaction, async token =>
        {
            var lockKey = $"{tenant.RequireTenantId():D}|sales:collection:{request.IdempotencyKey:D}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", token);
            await LockSaleCorrectionsAsync(saleId, token);
            var sale = await db.Sales.AsNoTracking().SingleOrDefaultAsync(row => row.Id == saleId, token)
                ?? throw new NotFoundException("Venta", saleId);
            var existing = await db.SaleCollections.AsNoTracking()
                .SingleOrDefaultAsync(row => row.IdempotencyKey == request.IdempotencyKey, token);
            if (existing is not null)
            {
                if (existing.SaleId == saleId && existing.Date == request.Date && existing.Amount == request.Amount
                    && existing.BankAccountId == request.BankAccountId && existing.Reference == reference)
                    return ToCollectionResponse(existing);
                throw new ConflictException("sale_collection_idempotency_conflict", "La clave ya corresponde a otro cobro.");
            }

            if (!sale.IsCredit || sale.Status != SaleStatus.Confirmed || sale.JournalEntryId is not { } saleJournal)
                throw new DomainException("sale_collection_requires_credit_sale", "El cobro requiere una venta a crédito confirmada.");
            if (request.Date < sale.SaleDate)
                throw new DomainException("sale_collection_date_invalid", "La fecha del cobro no puede ser anterior a la venta.");

            var returned = await db.SaleReturnLines.Where(row => row.SaleId == saleId).SumAsync(row => row.Subtotal + row.Tax, token);
            var collected = await db.SaleCollections.Where(row => row.SaleId == saleId).SumAsync(row => row.Amount, token);
            var balance = sale.Total - returned - collected;
            if (request.Amount > balance)
                throw new DomainException("sale_collection_exceeds_balance", "El importe del cobro supera el saldo de la venta.");

            // La primera línea de la venta a crédito contiene la cuenta por cobrar original.
            var receivable = await generalLedger.FindPostedLineAsync(saleJournal, 1, null, token)
                ?? throw new DomainException("sale_collection_ledger_unavailable", "No se encontró la cuenta por cobrar del asiento original.");
            var bankCode = await bankAccounts.RequireActiveLedgerCodeAsync(request.BankAccountId, token);
            if (bankCode == receivable.AccountCode)
                throw new DomainException("sale_collection_account_conflict", "El banco y la cuenta por cobrar deben ser cuentas distintas.");

            var id = Guid.CreateVersion7();
            var posting = await accounting.PostAsync(new PostingRequest(
                $"sales:collection:{id:D}", SalesModule.Module, "collection", id, request.Date, $"Cobro de venta {sale.Number}",
                [new PostingLine(bankCode, request.Amount, 0m, reference),
                    new PostingLine(receivable.AccountCode, 0m, request.Amount, "Aplicación a cuentas por cobrar")]), token);
            var collection = SaleCollection.Create(id, sale, request.IdempotencyKey, request.BankAccountId, request.Date,
                request.Amount, balance - request.Amount, reference, posting.JournalEntryId, tenant.UserId);
            db.SaleCollections.Add(collection);
            await db.SaveChangesAsync(token);
            return ToCollectionResponse(collection);
        }, ct);
    }

    private async Task RequireNoCollectionsForCorrectionAsync(Guid saleId, CancellationToken ct)
    {
        if (await db.SaleCollections.AnyAsync(row => row.SaleId == saleId, ct))
            throw new ConflictException("sale_has_collections", "La venta tiene cobros registrados y requiere una corrección con reintegro del cobro.");
    }

    private static SaleCollectionResponse ToCollectionResponse(SaleCollection row) =>
        new(row.Id, row.SaleId, row.Date, row.Amount, row.BalanceAfter, row.BankAccountId, row.Reference, row.JournalEntryId);
}
