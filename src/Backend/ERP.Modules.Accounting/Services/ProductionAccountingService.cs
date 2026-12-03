using ERP.BuildingBlocks.Domain;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Models;
using Microsoft.EntityFrameworkCore;

namespace ERP.Modules.Accounting.Services;

public sealed class ProductionAccountingService(AccountingDbContext db, SharedTenantTransactionContext shared,
    IAccountingPostingService posting) : IProductionAccountingService
{
    public Task<IReadOnlyList<ProductionAccountOption>> GetAccountsAsync(CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync<IReadOnlyList<ProductionAccountOption>>(shared, async ct =>
            await db.Accounts.AsNoTracking().Where(a => a.IsActive && a.AllowsPosting && (a.Kind == AccountKind.Asset || a.Kind == AccountKind.Expense))
                .OrderBy(a => a.Code).Select(a => new ProductionAccountOption(a.Code, a.Name, a.Kind.ToString())).ToListAsync(ct), cancellationToken);

    public Task ValidateAsync(ProductionAccounts accounts, bool requiresOverhead, CancellationToken cancellationToken) =>
        db.InTenantTransactionAsync(shared, async ct =>
        {
            ArgumentNullException.ThrowIfNull(accounts);
            var required = new List<(string? Code, AccountKind Kind)> { (accounts.Materials, AccountKind.Asset), (accounts.FinishedGoods, AccountKind.Asset) };
            if (requiresOverhead || accounts.Overhead is not null) { required.Add((accounts.Overhead, AccountKind.Expense)); }
            foreach (var (code, kind) in required.OrderBy(a => a.Code, StringComparer.Ordinal))
            {
                var normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
                var account = await db.Accounts.FromSqlInterpolated($"SELECT * FROM accounting.accounts WHERE code = {normalized} FOR SHARE")
                    .AsNoTracking().SingleOrDefaultAsync(ct);
                if (account is null || !account.IsActive || !account.AllowsPosting || account.Kind != kind)
                {
                    throw new DomainException("production_account_not_configured", "Configure cuentas de movimiento activas de esta empresa: activos para materiales/terminados y gastos para indirectos absorbidos.");
                }
            }

            return true;
        }, cancellationToken);

    public async Task<PostingResult> PostAsync(Guid orderId, DateOnly date, ProductionAccounts accounts,
        decimal materialCost, decimal overheadCost, CancellationToken cancellationToken)
    {
        if (materialCost < 0m || overheadCost < 0m || materialCost + overheadCost <= 0m
            || !AccountingMoney.HasValidScale(materialCost) || !AccountingMoney.HasValidScale(overheadCost))
        {
            throw new DomainException("production_cost_invalid", "El costo total debe ser positivo, sin importes negativos y con hasta dos decimales.");
        }

        await ValidateAsync(accounts, overheadCost > 0m, cancellationToken);
        var lines = new List<PostingLine> { new(accounts.FinishedGoods, materialCost + overheadCost, 0m, "Producción terminada") };
        if (materialCost > 0m) { lines.Add(new(accounts.Materials, 0m, materialCost, "Consumo real de materiales")); }
        if (overheadCost > 0m) { lines.Add(new(accounts.Overhead!, 0m, overheadCost, "Indirectos devengados absorbidos")); }
        return await posting.PostAsync(new PostingRequest($"production:order:{orderId:D}", "production", "order", orderId, date,
            $"Cierre de producción {orderId:D}", lines), cancellationToken);
    }
}
