namespace ERP.Modules.Accounting.Contracts;

/// <summary>Cuentas explícitas de una versión de receta; no amplía las funciones cerradas de ACC-04.</summary>
public sealed record ProductionAccounts(string Materials, string FinishedGoods, string? Overhead = null);
public sealed record ProductionAccountOption(string Code, string Name, string Kind);

/// <summary>Capitaliza materiales e indirectos previamente devengados, sin registrar pagos ni obligaciones nuevas.</summary>
public interface IProductionAccountingService
{
    Task<IReadOnlyList<ProductionAccountOption>> GetAccountsAsync(CancellationToken cancellationToken);
    Task ValidateAsync(ProductionAccounts accounts, bool requiresOverhead, CancellationToken cancellationToken);
    Task<PostingResult> PostAsync(Guid orderId, DateOnly date, ProductionAccounts accounts,
        decimal materialCost, decimal overheadCost, CancellationToken cancellationToken);
}
