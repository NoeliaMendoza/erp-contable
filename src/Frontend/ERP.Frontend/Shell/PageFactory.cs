using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Payroll;
using ERP.Frontend.Modules.Payroll.ViewModels;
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
public sealed class PageFactory(ErpApiClient api, SessionState session, IAuthenticationService auth,
    IDashboardRealtime? realtime = null, IHttpClientFactory? httpClients = null)
{
    /// <summary>Cliente HTTP con espera larga para el chat de Orvi.</summary>
    public const string AssistantHttpClient = "assistant";

    public INavigator Navigator { get; set; } = null!;

    internal Action<ViewModelBase>? OpenShellPage { get; set; }
    internal Action<ViewModelBase, string, string>? OpenDashboardPage { get; set; }
    internal Action? ReturnToDashboard { get; set; }

    public LoginViewModel Login(string? notice = null) => new(auth, api, session, this, notice);

    public TenantSelectionViewModel TenantSelection(MyProfile profile) => new(auth, api, session, this, profile);

    public ShellViewModel Shell(CurrentTenant tenant) => new(session, this, tenant, auth, api);

    public OperationsDashboardViewModel Dashboard() => new(api, session, this, realtime);
    public DashboardViewModel CompanySettings() => new(api, session, this, PlatformLive());
    internal void ShowDashboardSales(SalesListFilter filter) =>
        OpenDashboardPage?.Invoke(new SalesViewModel(new SalesApi(api), new InventoryApi(api), session, filter), "Ventas", filter.Title);
    internal void ShowDashboardSaleDetail(Guid saleId, Guid tenantId) =>
        OpenDashboardPage?.Invoke(new SaleDetailViewModel(new SalesApi(api.ForTenant(tenantId)), saleId, () => ReturnToDashboard?.Invoke()),
            "Ventas", "Detalle de venta");
    internal void ShowDashboardPayables() => OpenDashboardPage?.Invoke(PurchasePayables(), "Cuentas por pagar", "Cuentas por pagar");
    internal void ShowDashboardStock(Guid? warehouseId) =>
        OpenDashboardPage?.Invoke(new StockViewModel(InventoryData(), session.Can("inventory.movements.register"),
            belowMinimumOnly: true, initialWarehouse: warehouseId, live: new(realtime, session.TenantId)), "Existencias", "Existencias bajo mínimo");

    public ComponentGalleryViewModel UiGallery() => new();

    public ReportingDashboardViewModel ReportingDashboard() =>
        new(new SalesApi(api), new InventoryApi(api), new JournalReportApi(api),
            new InventoryLiveRefresh(realtime, session.TenantId, "sales", "purchases", "inventory"),
            companyName: session.TenantName);

    public AtsPreviewViewModel AtsPreview() => new(new AtsApi(api));

    public PayrollViewModel Payroll() => new(new PayrollApi(TenantApi()), session, PlatformLive());

    public ProductionViewModel Production() => new(new ProductionApi(TenantApi()), session);

    public SriIssuancePendingViewModel SriIssuancePending() => new(new SalesApi(TenantApi()));

    private ErpApiClient TenantApi() => session.TenantId is { } tenantId ? api.ForTenant(tenantId) : api;

    public BranchesViewModel Branches() => new(api, session, PlatformLive());

    public MembershipRolesViewModel MembershipRoles() => new(api, session, PlatformLive());

    /// <summary>Aviso por WebSocket de cambios en los datos de la empresa (sucursales, emisores, usuarios).</summary>
    private InventoryLiveRefresh PlatformLive() => new(realtime, session.TenantId, "platform");

    public ModulePlaceholderViewModel Placeholder(FrontendModule module) => new(module);

    // Contabilidad (Romero)
    public AccountsViewModel AccountingAccounts() => new(new AccountingApi(api), session);

    public JournalViewModel AccountingJournal()
    {
        JournalViewModel? page = null;
        page = new JournalViewModel(new JournalApi(api), new GeneralLedgerApi(api), session, saleId => OpenShellPage?.Invoke(
            new SaleDetailViewModel(new SalesApi(api), saleId, () => OpenShellPage?.Invoke(page!), "Volver a Libro diario")));
        return page;
    }

    public GeneralLedgerViewModel AccountingGeneralLedger() =>
        new(new GeneralLedgerApi(api), new JournalApi(api), new AccountingApi(api), session,
            trialBalanceApi: new TrialBalanceApi(api),
            openTrialBalance: () => OpenShellPage?.Invoke(AccountingTrialBalance()));

    public TrialBalanceViewModel AccountingTrialBalance()
    {
        TrialBalanceViewModel? vm = null;
        vm = new(new TrialBalanceApi(api), openLedger: (accountId, from, to) =>
            OpenAccountingLedger(accountId, from, to, vm!), companyName: session.TenantName);
        return vm;
    }

    public IncomeStatementViewModel AccountingIncomeStatement()
    {
        IncomeStatementViewModel? vm = null;
        vm = new(new FinancialStatementsApi(api),
            openLedger: (accountId, from, to) => OpenAccountingLedger(accountId, from, to, vm!),
            companyName: session.TenantName, chartApi: ChartApi());
        return vm;
    }

    public BalanceSheetViewModel AccountingBalanceSheet()
    {
        BalanceSheetViewModel? vm = null;
        vm = new(new FinancialStatementsApi(api),
            openLedger: (accountId, from, to) => OpenAccountingLedger(accountId, from, to, vm!),
            openIncomeStatement: (from, to) => OpenAccountingIncomeStatement(from, to, vm!),
            companyName: session.TenantName,
            chartApi: ChartApi());
        return vm;
    }

    /// <summary>Plan de cuentas para agrupar los estados financieros, solo si el usuario puede leerlo.</summary>
    private AccountingApi? ChartApi() => session.Can("accounting.accounts.read") ? new AccountingApi(api) : null;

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
            goBack: () => OpenShellPage?.Invoke(backToPage),
            companyName: session.TenantName, chartApi: ChartApi());
        OpenShellPage?.Invoke(vm);
    }

    public ManualJournalViewModel AccountingManualJournal() =>
        new(new ManualJournalApi(api), new AccountingApi(api), session, costCentersApi: new BudgetApi(api));

    public CostCentersViewModel AccountingCostCenters() => new(new BudgetApi(api), session);

    public BudgetsViewModel AccountingBudgets() => new(new BudgetApi(api), session);

    public PostingAccountsViewModel AccountingPostingAccounts() =>
        new(new PostingAccountsApi(api), new AccountingApi(api), session);

    public PeriodsViewModel AccountingPeriods() => new(new PeriodsApi(api), session);

    public FixedAssetsViewModel AccountingFixedAssets() => new(new FixedAssetsApi(api), session,
        session.Can("accounting.cost-centers.read") ? new BudgetApi(api) : null);

    // Inventario (Mendoza)
    public UnitsViewModel InventoryUnits() => new(InventoryData(), session, new(realtime, session.TenantId));

    public ProductsViewModel InventoryProducts() => new(InventoryData(), session, new(realtime, session.TenantId));

    public CategoriesViewModel InventoryCategories() => new(InventoryData(), session, new(realtime, session.TenantId));

    public PriceListsViewModel InventoryPriceLists() => new(InventoryData(), session, new(realtime, session.TenantId));

    public StockViewModel InventoryStock() => new(InventoryData(), session.Can("inventory.movements.register"),
        live: new(realtime, session.TenantId));

    public LossPreventionViewModel InventoryLossPrevention()
    {
        var client = httpClients is null ? TenantApi() : new ErpApiClient(httpClients.CreateClient(AssistantHttpClient));
        if (httpClients is not null && session.TenantId is { } tenantId)
        {
            client = client.ForTenant(tenantId);
        }

        return new(new LossPreventionApi(client), session, new(realtime, session.TenantId));
    }

    public WarehousesViewModel InventoryWarehouses() => new(InventoryData(), session, new(realtime, session.TenantId));

    public TraceabilityViewModel InventoryTraceability()
    {
        var page = new TraceabilityViewModel(InventoryData(), session, session.TenantId is { } tenantId ? api.ForTenant(tenantId) : api,
            new(realtime, session.TenantId));
        page.OpenSale = saleId => OpenShellPage?.Invoke(
            new SaleDetailViewModel(new SalesApi(api), saleId, () => OpenShellPage?.Invoke(page), "Volver a Lotes y series"));
        return page;
    }

    private InventoryApi InventoryData() => new(session.TenantId is { } tenantId ? api.ForTenant(tenantId) : api);

    public SalesViewModel Sales()
    {
        var sales = new SalesViewModel(new SalesApi(api), new InventoryApi(api), session);
        sales.OpenSaleDetail = sale => OpenShellPage?.Invoke(
            new SaleDetailViewModel(new SalesApi(api), sale.Id, () => OpenShellPage?.Invoke(sales), "Volver a Ventas"));
        return sales;
    }
    public ReceivablesViewModel SalesReceivables()
    {
        var page = new ReceivablesViewModel(new SalesApi(api), session, new(realtime, session.TenantId, "sales"));
        page.OpenSale = saleId => OpenShellPage?.Invoke(
            new SaleDetailViewModel(new SalesApi(api), saleId, () => OpenShellPage?.Invoke(page), "Volver a Cartera"));
        return page;
    }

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
