using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Modules.Purchases;
using ERP.Frontend.Modules.Purchases.ViewModels;
using ERP.Frontend.Modules.Reporting;
using ERP.Frontend.Modules.Reporting.ViewModels;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Modules.Ui.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Shell;

/// <summary>Crea ViewModels con sus dependencias. Cada módulo agrega aquí sus páginas.</summary>
public sealed class PageFactory(ErpApiClient api, SessionState session, FrontendSettings settings, IAuthenticationService auth)
{
    public INavigator Navigator { get; set; } = null!;

    internal Action<ViewModelBase>? OpenShellPage { get; set; }

    public LoginViewModel Login(string? notice = null) => new(auth, api, session, this, settings.ApiBaseUrl, notice);

    public TenantSelectionViewModel TenantSelection(MyProfile profile) => new(auth, api, session, this, profile);

    public ShellViewModel Shell(CurrentTenant tenant) => new(session, this, tenant, auth, api);

    public DashboardViewModel Dashboard() => new(api, session, this);

    public ComponentGalleryViewModel UiGallery() => new();

    public ReportingDashboardViewModel ReportingDashboard() =>
        new(new SalesApi(api), new InventoryApi(api), new JournalReportApi(api));

    public AtsPreviewViewModel AtsPreview() => new(new AtsApi(api));

    public BranchesViewModel Branches() => new(api, session);

    public MembershipRolesViewModel MembershipRoles() => new(api, session);

    public ModulePlaceholderViewModel Placeholder(FrontendModule module) => new(module);

    // Contabilidad (Romero)
    public AccountsViewModel AccountingAccounts() => new(new AccountingApi(api), session);

    public JournalViewModel AccountingJournal() => new(new JournalApi(api));

    public GeneralLedgerViewModel AccountingGeneralLedger() =>
        new(new GeneralLedgerApi(api), new JournalApi(api), new AccountingApi(api), session,
            trialBalanceApi: new TrialBalanceApi(api),
            openTrialBalance: () => OpenShellPage?.Invoke(AccountingTrialBalance()));

    public TrialBalanceViewModel AccountingTrialBalance()
    {
        TrialBalanceViewModel? vm = null;
        vm = new(new TrialBalanceApi(api), openLedger: (accountId, from, to) =>
            OpenAccountingLedger(accountId, from, to, vm!));
        return vm;
    }

    public IncomeStatementViewModel AccountingIncomeStatement()
    {
        IncomeStatementViewModel? vm = null;
        vm = new(new FinancialStatementsApi(api),
            openLedger: (accountId, from, to) => OpenAccountingLedger(accountId, from, to, vm!));
        return vm;
    }

    public BalanceSheetViewModel AccountingBalanceSheet()
    {
        BalanceSheetViewModel? vm = null;
        vm = new(new FinancialStatementsApi(api),
            openLedger: (accountId, from, to) => OpenAccountingLedger(accountId, from, to, vm!),
            openIncomeStatement: (from, to) => OpenAccountingIncomeStatement(from, to, vm!));
        return vm;
    }

    private void OpenAccountingLedger(Guid accountId, DateOnly from, DateOnly to, ViewModelBase backToPage) =>
        OpenShellPage?.Invoke(new GeneralLedgerViewModel(
            new GeneralLedgerApi(api), new JournalApi(api), new AccountingApi(api), session,
            accountId, from, to, () => OpenShellPage?.Invoke(backToPage),
            trialBalanceApi: new TrialBalanceApi(api),
            openTrialBalance: () => OpenShellPage?.Invoke(AccountingTrialBalance())));

    private void OpenAccountingIncomeStatement(DateOnly from, DateOnly to, ViewModelBase backToPage)
    {
        IncomeStatementViewModel? vm = null;
        vm = new(new FinancialStatementsApi(api),
            openLedger: (accountId, ledgerFrom, ledgerTo) => OpenAccountingLedger(accountId, ledgerFrom, ledgerTo, vm!),
            initialFrom: from,
            initialTo: to,
            goBack: () => OpenShellPage?.Invoke(backToPage));
        OpenShellPage?.Invoke(vm);
    }

    public ManualJournalViewModel AccountingManualJournal() =>
        new(new ManualJournalApi(api), new AccountingApi(api), session, costCentersApi: new BudgetApi(api));

    public CostCentersViewModel AccountingCostCenters() => new(new BudgetApi(api), session);

    public BudgetsViewModel AccountingBudgets() => new(new BudgetApi(api), session);

    public PostingAccountsViewModel AccountingPostingAccounts() =>
        new(new PostingAccountsApi(api), new AccountingApi(api), session);

    public PeriodsViewModel AccountingPeriods() => new(new PeriodsApi(api), session);

    public FixedAssetsViewModel AccountingFixedAssets() => new(new FixedAssetsApi(api), session);

    // Inventario (Mendoza)
    public UnitsViewModel InventoryUnits() => new(new InventoryApi(api), session);

    public ProductsViewModel InventoryProducts() => new(new InventoryApi(api), session);

    public CategoriesViewModel InventoryCategories() => new(new InventoryApi(api), session);

    public PriceListsViewModel InventoryPriceLists() => new(new InventoryApi(api), session);

    public StockViewModel InventoryStock() => new(new InventoryApi(api), session.Can("inventory.movements.register"));

    public SalesViewModel Sales() => new(new SalesApi(api), new InventoryApi(api), session);
    public CustomersViewModel Customers() => new(new SalesApi(api), session, new InventoryApi(api));
    public SuppliersViewModel PurchaseSuppliers() => new(new PurchasesApi(api), session);
    public PurchasesViewModel Purchases() => new(new PurchasesApi(api), new InventoryApi(api), session);
    public PayablesViewModel PurchasePayables() => new(new PurchasesApi(api), session);
    public BankTreasuryViewModel PurchaseBankTreasury() => new(new BankTreasuryApi(api));
}

/// <summary>Módulos funcionales conocidos por el escritorio (el código coincide con tenant_features en la API).</summary>
public sealed record FrontendModule(string FeatureCode, string Title, string Owner, string Summary);

public static class FrontendModules
{
    public static readonly IReadOnlyList<FrontendModule> Pending = [];
}
