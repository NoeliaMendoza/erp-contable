using Avalonia.Controls;
using Avalonia.Controls.Templates;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Accounting.Views;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Modules.Payroll.ViewModels;
using ERP.Frontend.Modules.Payroll.Views;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Modules.Platform.Views;
using ERP.Frontend.Modules.Purchases.ViewModels;
using ERP.Frontend.Modules.Purchases.Views;
using ERP.Frontend.Modules.Reporting.ViewModels;
using ERP.Frontend.Modules.Reporting.Views;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Modules.Sales.Views;
using ERP.Frontend.Modules.Ui.ViewModels;
using ERP.Frontend.Modules.Ui.Views;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shell;

namespace ERP.Frontend;

/// <summary>
/// Asocia ViewModels con vistas de forma explícita (sin reflexión, compatible con trimming).
/// Cada módulo agrega aquí sus pares VM → Vista.
/// </summary>
public sealed class ViewLocator : IDataTemplate
{
    private static readonly Dictionary<Type, Func<Control>> Views = new()
    {
        [typeof(CostCentersViewModel)] = () => new CostCentersView(),
        [typeof(BudgetsViewModel)] = () => new BudgetsView(),
        [typeof(LoginViewModel)] = () => new LoginView(),
        [typeof(TenantSelectionViewModel)] = () => new TenantSelectionView(),
        [typeof(ShellViewModel)] = () => new ShellView(),
        [typeof(DashboardViewModel)] = () => new DashboardView(),
        [typeof(OperationsDashboardViewModel)] = () => new OperationsDashboardView(),
        [typeof(SaleDetailViewModel)] = () => new SaleDetailView(),
        [typeof(BranchesViewModel)] = () => new BranchesView(),
        [typeof(MembershipRolesViewModel)] = () => new MembershipRolesView(),
        [typeof(ComponentGalleryViewModel)] = () => new ComponentGalleryView(),
        [typeof(ReportingDashboardViewModel)] = () => new ReportingDashboardView(),
        [typeof(AtsPreviewViewModel)] = () => new AtsPreviewView(),
        [typeof(PayrollViewModel)] = () => new PayrollView(),
        [typeof(ProductionViewModel)] = () => new ProductionView(),
        [typeof(SriIssuancePendingViewModel)] = () => new SriIssuancePendingView(),
        [typeof(ModulePlaceholderViewModel)] = () => new ModulePlaceholderView(),

        // Contabilidad (Romero)
        [typeof(AccountsViewModel)] = () => new AccountsView(),
        [typeof(JournalViewModel)] = () => new JournalView(),
        [typeof(GeneralLedgerViewModel)] = () => new GeneralLedgerView(),
        [typeof(TrialBalanceViewModel)] = () => new TrialBalanceView(),
        [typeof(IncomeStatementViewModel)] = () => new IncomeStatementView(),
        [typeof(BalanceSheetViewModel)] = () => new BalanceSheetView(),
        [typeof(ManualJournalViewModel)] = () => new ManualJournalView(),
        [typeof(PostingAccountsViewModel)] = () => new PostingAccountsView(),
        [typeof(PeriodsViewModel)] = () => new PeriodsView(),
        [typeof(FixedAssetsViewModel)] = () => new FixedAssetsView(),

        // Inventario (Mendoza)
        [typeof(UnitsViewModel)] = () => new UnitsView(),
        [typeof(ProductsViewModel)] = () => new ProductsView(),
        [typeof(CategoriesViewModel)] = () => new CategoriesView(),
        [typeof(PriceListsViewModel)] = () => new PriceListsView(),
        [typeof(StockViewModel)] = () => new StockView(),
        [typeof(TraceabilityViewModel)] = () => new TraceabilityView(),
        [typeof(ReceivablesViewModel)] = () => new ReceivablesView(),
        [typeof(WarehousesViewModel)] = () => new WarehousesView(),
        [typeof(LossPreventionViewModel)] = () => new LossPreventionView(),
        [typeof(SalesViewModel)] = () => new SalesView(),
        [typeof(CustomersViewModel)] = () => new CustomersView(),
        [typeof(SuppliersViewModel)] = () => new SuppliersView(),
        [typeof(PurchasesViewModel)] = () => new PurchasesView(),
        [typeof(PayablesViewModel)] = () => new PayablesView(),
        [typeof(BankTreasuryViewModel)] = () => new BankTreasuryView(),
    };

    public Control Build(object? param) =>
        param is not null && Views.TryGetValue(param.GetType(), out var factory)
            ? factory()
            : new TextBlock { Text = $"Vista no registrada para {param?.GetType().Name}" };

    public bool Match(object? data) => data is ViewModelBase;
}
