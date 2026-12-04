using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Purchases.Data;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Purchases.Services;

public sealed class PurchaseBankAccountService(PurchasesDbContext db, ITenantContext tenant)
{
    public Task<List<PurchaseBankAccountResponse>> ListActiveAsync(CancellationToken ct) =>
        db.InTenantTransactionAsync(token => db.BankAccounts.AsNoTracking().Where(bank => bank.IsActive)
            .OrderBy(bank => bank.Name).ThenBy(bank => bank.Id)
            .Select(bank => new PurchaseBankAccountResponse(bank.Id, bank.Name, bank.LastFour, bank.IsActive))
            .ToListAsync(token), ct);

    public Task<PurchaseBankAccountResponse> CreateAsync(CreatePurchaseBankAccountRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var bank = PurchaseBankAccount.Create(tenant.RequireTenantId(), request.Name, request.LastFour, request.LedgerAccountCode);
            db.BankAccounts.Add(bank);
            await db.SaveChangesAsync(token);
            return ToResponse(bank);
        }, ct);

    public Task<PurchaseBankAccountResponse> SetStatusAsync(Guid id, bool isActive, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            var bank = await db.BankAccounts.SingleOrDefaultAsync(bank => bank.Id == id, token)
                ?? throw new NotFoundException("Cuenta bancaria", id);
            bank.SetActive(isActive);
            await db.SaveChangesAsync(token);
            return ToResponse(bank);
        }, ct);

    private static PurchaseBankAccountResponse ToResponse(PurchaseBankAccount bank) =>
        new(bank.Id, bank.Name, bank.LastFour, bank.IsActive);
}
