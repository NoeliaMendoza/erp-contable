using ERP.BuildingBlocks.Security;
using ERP.Infrastructure.Persistence;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Services;
using ERP.Modules.Accounting.Validators;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.Modules.Accounting;

/// <summary>
/// Módulo Contabilidad (Romero). ACC-01: CRUD del plan de cuentas con persistencia y aislamiento por empresa.
/// Incluye además el registro idempotente de asientos usado por Ventas.
/// </summary>
public static class AccountingModule
{
    public const string Module = "accounting";

    public static readonly ModuleDescriptor Descriptor = new(Module, "Contabilidad", "Integrante 2");

    public static IServiceCollection AddAccountingModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddControllers().AddApplicationPart(typeof(AccountingModule).Assembly);
        services.AddModuleDbContext<AccountingDbContext>(configuration, AccountingDbContext.Schema);
        services.AddScoped<IAccountingPostingService, AccountingPostingService>();
        services.AddScoped<ICommercialCorrectionQuery, CommercialCorrectionQuery>();
        services.AddScoped<AccountService>();
        services.AddScoped<JournalService>();
        services.AddScoped<ManualJournalService>();
        services.AddScoped<CostCenterService>();
        services.AddScoped<IProductionAccountingService, ProductionAccountingService>();
        services.AddScoped<BudgetService>();
        services.AddScoped<IBudgetExecutionService>(sp => sp.GetRequiredService<BudgetService>());
        services.AddScoped<TrialBalanceService>();
        services.AddScoped<ITrialBalanceService>(sp => sp.GetRequiredService<TrialBalanceService>());
        services.AddScoped<GeneralLedgerService>();
        services.AddScoped<IGeneralLedgerService>(sp => sp.GetRequiredService<GeneralLedgerService>());
        services.AddScoped<FinancialStatementsService>();
        services.AddScoped<IFinancialStatementsService>(sp => sp.GetRequiredService<FinancialStatementsService>());
        services.AddScoped<FixedAssetService>();

        // ACC-04: el contrato y el servicio de configuración son el mismo objeto; otros módulos solo
        // ven IPostingAccountMap y la pantalla de Contabilidad usa además las operaciones de escritura.
        services.AddScoped<PostingAccountMapService>();
        services.AddScoped<IPostingAccountMap>(sp => sp.GetRequiredService<PostingAccountMapService>());
        // ACC-04 (períodos): contrato y servicio son el mismo objeto; no declara permisos nuevos y
        // reutiliza accounting.entries.read para consultar y accounting.periods.close para administrar.
        services.AddScoped<AccountingPeriodService>();
        services.AddScoped<IAccountingPeriodService>(sp => sp.GetRequiredService<AccountingPeriodService>());
        services.AddValidatorsFromAssemblyContaining<SaveAccountRequestValidator>();
        services.AddSingleton<IPermissionProvider, AccountingPermissionProvider>();
        return services;
    }
}

public static class AccountingPermissions
{
    public const string AccountsRead = "accounting.accounts.read";
    public const string AccountsWrite = "accounting.accounts.write";
    public const string CostCentersRead = "accounting.cost-centers.read";
    public const string CostCentersWrite = "accounting.cost-centers.write";
    public const string BudgetsRead = "accounting.budgets.read";
    public const string BudgetsWrite = "accounting.budgets.write";

    // Compatibilidad con el catálogo anterior; los endpoints ACC-01 solo autorizan AccountsWrite.
    public const string AccountsManage = "accounting.accounts.manage";
    public const string EntriesRead = "accounting.entries.read";
    public const string EntriesPost = "accounting.entries.post";
    public const string EntriesReverse = "accounting.entries.reverse";
    public const string PeriodsClose = "accounting.periods.close";

    /// <summary>
    /// Configurar las cuentas por operación (ACC-04). Separado de <see cref="AccountsWrite"/> a
    /// propósito: decide con qué cuentas quedarán los asientos de Ventas y Compras, no solo el plan.
    /// </summary>
    public const string PostingMapWrite = "accounting.posting-map.write";
    public const string FixedAssetsRead = "accounting.fixed-assets.read";
    public const string FixedAssetsWrite = "accounting.fixed-assets.write";
    public const string FixedAssetsPost = "accounting.fixed-assets.post";
    public const string FixedAssetsReverse = "accounting.fixed-assets.reverse";
    public const string FixedAssetsReconcile = "accounting.fixed-assets.reconcile";
}

public sealed class AccountingPermissionProvider : IPermissionProvider
{
    public IEnumerable<PermissionDefinition> GetPermissions() =>
    [
        new(AccountingPermissions.AccountsRead, AccountingModule.Module, "Consultar plan de cuentas"),
        new(AccountingPermissions.AccountsWrite, AccountingModule.Module, "Crear, editar y desactivar cuentas contables"),
        new(AccountingPermissions.CostCentersRead, AccountingModule.Module, "Consultar centros de costos"),
        new(AccountingPermissions.CostCentersWrite, AccountingModule.Module, "Crear, editar y desactivar centros de costos"),
        new(AccountingPermissions.BudgetsRead, AccountingModule.Module, "Consultar presupuesto y ejecución por centro"),
        new(AccountingPermissions.BudgetsWrite, AccountingModule.Module, "Registrar y editar presupuestos sin ejecución"),
        new(AccountingPermissions.AccountsManage, AccountingModule.Module, "Administrar plan de cuentas"),
        new(AccountingPermissions.EntriesRead, AccountingModule.Module, "Consultar asientos y libros"),
        new(AccountingPermissions.EntriesPost, AccountingModule.Module, "Contabilizar asientos"),
        new(AccountingPermissions.EntriesReverse, AccountingModule.Module, "Reversar asientos contabilizados"),
        new(AccountingPermissions.PeriodsClose, AccountingModule.Module, "Cerrar y reabrir períodos contables"),
        new(AccountingPermissions.PostingMapWrite, AccountingModule.Module, "Configurar las cuentas por operación"),
        new(AccountingPermissions.FixedAssetsRead, AccountingModule.Module, "Consultar activos fijos y depreciación"),
        new(AccountingPermissions.FixedAssetsWrite, AccountingModule.Module, "Registrar activos y bajas"),
        new(AccountingPermissions.FixedAssetsPost, AccountingModule.Module, "Contabilizar depreciación de activos"),
        new(AccountingPermissions.FixedAssetsReverse, AccountingModule.Module, "Reversar operaciones de activos fijos"),
        new(AccountingPermissions.FixedAssetsReconcile, AccountingModule.Module, "Conciliar auxiliar de activos con el mayor"),
    ];
}
