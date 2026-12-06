using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Purchases.Data;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Purchases.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Purchases.Services;

public sealed class PurchaseBankAccountService(PurchasesDbContext db, ITenantContext tenant, TimeProvider clock,
    SharedTenantTransactionContext transaction, IAccountingPeriodService periods) : IBankAccountDirectory
{
    public Task<List<PurchaseBankAccountResponse>> ListActiveAsync(CancellationToken ct) =>
        ListAsync(includeInactive: false, ct);

    public Task<string> RequireActiveLedgerCodeAsync(Guid bankId, CancellationToken ct) =>
        db.InTenantTransactionAsync(transaction, async token =>
            await db.BankAccounts.AsNoTracking().Where(bank => bank.Id == bankId && bank.IsActive)
                .Select(bank => bank.LedgerAccountCode).SingleOrDefaultAsync(token)
            ?? throw new NotFoundException("Cuenta bancaria activa", bankId), ct);

    public Task<List<PurchaseBankAccountResponse>> ListForReconciliationAsync(CancellationToken ct) =>
        ListAsync(includeInactive: true, ct);

    private Task<List<PurchaseBankAccountResponse>> ListAsync(bool includeInactive, CancellationToken ct) =>
        db.InTenantTransactionAsync(token => db.BankAccounts.AsNoTracking().Where(bank => includeInactive || bank.IsActive)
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

    public Task<BankStatementPreview> PreviewStatementAsync(Guid id, BankStatementCsvRequest request, CancellationToken ct) =>
        db.InTenantTransactionAsync(async token =>
        {
            await RequireActiveBankAsync(id, token);
            return await ExcludeImportedRowsAsync(id, BankStatementCsv.Parse(request.Csv), token);
        }, ct);

    public Task<BankStatementImportResponse> ImportStatementAsync(Guid id, BankStatementCsvRequest request, CancellationToken ct) =>
        db.InSharedTenantTransactionAsync(transaction, async token =>
        {
            var tenantId = tenant.RequireTenantId();
            await RequireActiveBankAsync(id, token);
            var preview = BankStatementCsv.Parse(request.Csv);
            if (preview.Issues.Any(issue => issue.Code == "bank_statement_row_invalid"))
                throw new DomainException("bank_statement_import_invalid", "Corrija las filas inválidas antes de importar el extracto.");

            var lockKey = $"{tenantId:D}|purchases:bank-statement:{id:D}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", token);
            var import = await ExcludeImportedRowsAsync(id, preview, token);
            DateOnly? checkedThrough = null;
            foreach (var date in import.AcceptedRows.Select(row => row.Date).Distinct().Order())
            {
                if (date <= checkedThrough) continue;
                checkedThrough = (await periods.RequireOpenForPostingAsync(date, token)).EndDate;
            }
            var now = clock.GetUtcNow();
            db.BankMovements.AddRange(import.AcceptedRows.Select(row =>
                PurchaseBankMovement.Create(tenantId, id, row.Date, row.Reference, row.Amount, row.Description, now, tenant.UserId)));
            await db.SaveChangesAsync(token);
            return new BankStatementImportResponse(import.AcceptedRows.Count, import.Issues.Count);
        }, ct);

    private async Task RequireActiveBankAsync(Guid id, CancellationToken ct)
    {
        if (!await db.BankAccounts.AnyAsync(bank => bank.Id == id && bank.IsActive, ct))
            throw new NotFoundException("Cuenta bancaria activa", id);
    }

    private async Task<BankStatementPreview> ExcludeImportedRowsAsync(Guid id, BankStatementPreview preview, CancellationToken ct)
    {
        if (preview.AcceptedRows.Count == 0) return preview;
        var keys = preview.AcceptedRows.Select(BankStatementCsv.Key).ToArray();
        var dates = keys.Select(key => key.Date).Distinct().ToArray();
        var references = keys.Select(key => key.Reference).Distinct().ToArray();
        var existing = await db.BankMovements.AsNoTracking()
            .Where(movement => movement.BankAccountId == id && dates.Contains(movement.Date) && references.Contains(movement.ReferenceKey))
            .Select(movement => new { movement.Date, movement.ReferenceKey, movement.Amount }).ToListAsync(ct);
        var known = existing.Select(movement => (movement.Date, movement.ReferenceKey, movement.Amount)).ToHashSet();

        var accepted = new List<BankStatementRow>();
        var issues = preview.Issues.ToList();
        foreach (var row in preview.AcceptedRows)
        {
            if (known.Contains(BankStatementCsv.Key(row)))
                issues.Add(new BankStatementIssue(row.RowNumber, "bank_statement_duplicate_imported",
                    "Este movimiento ya fue importado en la cuenta bancaria."));
            else
                accepted.Add(row);
        }

        return new BankStatementPreview(preview.TotalRows, accepted, issues.OrderBy(issue => issue.RowNumber).ToArray());
    }

    private static PurchaseBankAccountResponse ToResponse(PurchaseBankAccount bank) =>
        new(bank.Id, bank.Name, bank.LastFour, bank.IsActive);
}
