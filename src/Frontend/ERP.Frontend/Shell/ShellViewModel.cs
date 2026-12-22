using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;
using FluentIcons.Common;

namespace ERP.Frontend.Shell;

public sealed partial class MenuEntry : ObservableObject
{
    private readonly Func<ViewModelBase> _create;

    public MenuEntry(string title, Icon icon, Func<ViewModelBase> create, Action<MenuEntry> select)
    {
        Title = title;
        Icon = icon;
        _create = create;
        NavigateCommand = new RelayCommand(() => select(this));
    }

    public string Title { get; }

    public Icon Icon { get; }

    public ICommand NavigateCommand { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public ViewModelBase Create() => _create();
}

public sealed partial class MenuGroup(string title, Icon icon) : ObservableObject
{
    public string Title { get; } = title;

    public Icon Icon { get; } = icon;

    public ObservableCollection<MenuEntry> Items { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }
    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

/// <summary>
/// Shell con menú lateral. Muestra solo módulos habilitados para la empresa y acciones permitidas
/// (UX). La API vuelve a autorizar cada operación.
/// </summary>
public sealed partial class ShellViewModel : ViewModelBase
{
    private readonly SessionState _session;
    private readonly PageFactory _pages;
    private readonly IAuthenticationService _auth;
    private readonly ErpApiClient _api;
    private ViewModelBase? _filteredPage;

    public ShellViewModel(SessionState session, PageFactory pages, CurrentTenant tenant, IAuthenticationService auth, ErpApiClient api)
    {
        _session = session;
        _pages = pages;
        _pages.OpenShellPage = page => Content = page;
        _pages.OpenDashboardPage = OpenDashboardDestination;
        _auth = auth;
        _api = api;
        TenantName = tenant.Name;
        UserName = session.DisplayName ?? session.UserEmail ?? string.Empty;
        UserInitials = BuildInitials(UserName);

        var home = AddGroup("Inicio", Icon.Home);
        Dashboard = pages.Dashboard();
        Dashboard.ChangeTenant = () => ChangeTenantCommand.Execute(null);
        Dashboard.OpenCompanySettings = OpenCompanySettingsFromDashboard;
        AddEntry(home, "Resumen financiero", Icon.Home, () => Dashboard);
        _pages.ReturnToDashboard = () => HomeItem.NavigateCommand.Execute(null);

        var inventory = AddGroup("Inventario", Icon.BoxMultiple);
        if (session.EnabledFeatures.Contains("inventory"))
        {
            if (session.Can("inventory.losses.read"))
            {
                AddEntry(inventory, "Asistente anti-pérdidas", Icon.ShieldCheckmark, pages.InventoryLossPrevention);
            }

            if (session.Can("inventory.products.read"))
            {
                AddEntry(inventory, "Productos, kits y variantes", Icon.Box, pages.InventoryProducts);
            }

            if (session.Can("inventory.production.read"))
            {
                AddEntry(inventory, "Producción", Icon.BoxMultiple, pages.Production);
            }

            if (session.Can("inventory.kardex.read"))
            {
                AddEntry(inventory, "Existencias", Icon.Document, pages.InventoryStock);
                AddEntry(inventory, "Lotes y series", Icon.BarcodeScanner, pages.InventoryTraceability);
                AddEntry(inventory, "Bodegas", Icon.Building, pages.InventoryWarehouses);
            }

            if (session.Can("inventory.pricelists.read"))
            {
                AddEntry(inventory, "Listas de precios", Icon.Money, pages.InventoryPriceLists);
            }

            if (session.Can("inventory.categories.read"))
            {
                AddEntry(inventory, "Categorías", Icon.Tag, pages.InventoryCategories);
            }

            if (session.Can("inventory.units.read"))
            {
                AddEntry(inventory, "Unidades", Icon.Ruler, pages.InventoryUnits);
            }
        }

        var sales = AddGroup("Ventas", Icon.Cart);
        if (session.EnabledFeatures.Contains("sales"))
        {
            if (session.Can("sales.invoices.read") || session.Can("sales.invoices.issue"))
            {
                AddEntry(sales, "Facturas electrónicas SRI", Icon.Document, pages.SriIssuancePending);
            }
            if (session.Can("sales.customers.read"))
            {
                AddEntry(sales, "Clientes", Icon.People, pages.Customers);
            }

            if (session.Can("sales.invoices.issue") || session.Can("sales.invoices.read"))
            {
                AddEntry(sales, "Ventas", Icon.Cart, pages.Sales);
            }

            if (session.Can("sales.receivables.read") && session.Can("sales.invoices.read") && session.Can("sales.customers.read"))
            {
                AddEntry(sales, "Cartera", Icon.Money, pages.SalesReceivables);
            }
        }

        var purchases = AddGroup("Compras", Icon.ShoppingBag);
        if (session.EnabledFeatures.Contains("purchases") && session.Can("purchases.suppliers.read"))
        {
            AddEntry(purchases, "Proveedores", Icon.People, pages.PurchaseSuppliers);
        }

        if (session.EnabledFeatures.Contains("purchases")
            && (session.Can("purchases.documents.read") || session.Can("purchases.documents.register")))
        {
            AddEntry(purchases, "Compras", Icon.ShoppingBag, pages.Purchases);
        }

        if (session.EnabledFeatures.Contains("purchases") && session.Can("purchases.documents.read"))
        {
            AddEntry(purchases, "Cuentas por pagar", Icon.Document, pages.PurchasePayables);
        }

        var treasury = AddGroup("Tesorería", Icon.Money);
        if (session.EnabledFeatures.Contains("purchases") && session.Can("treasury.banks.manage"))
        {
            AddEntry(treasury, "Conciliación bancaria", Icon.ArrowSwap, pages.PurchaseBankTreasury);
        }

        var accounting = AddGroup("Contabilidad", Icon.Calculator);
        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.entries.post"))
        {
            AddEntry(accounting, "Asiento manual", Icon.Edit, pages.AccountingManualJournal);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.entries.read"))
        {
            AddEntry(accounting, "Libro diario", Icon.BookOpen, pages.AccountingJournal);
            AddEntry(accounting, "Libro mayor", Icon.BookOpen, pages.AccountingGeneralLedger);
            AddEntry(accounting, "Balance de comprobación", Icon.Document, pages.AccountingTrialBalance);
            AddEntry(accounting, "Estado de resultados", Icon.DataPie, pages.AccountingIncomeStatement);
            AddEntry(accounting, "Situación financiera", Icon.ChartMultiple, pages.AccountingBalanceSheet);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.budgets.read"))
        {
            AddEntry(accounting, "Presupuesto y ejecución", Icon.BookOpen, pages.AccountingBudgets);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.fixed-assets.read"))
        {
            AddEntry(accounting, "Activos fijos", Icon.Document, pages.AccountingFixedAssets);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.accounts.read"))
        {
            AddEntry(accounting, "Plan de cuentas", Icon.Document, pages.AccountingAccounts);
            AddEntry(accounting, "Cuentas por operación", Icon.ArrowRight, pages.AccountingPostingAccounts);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.cost-centers.read"))
        {
            AddEntry(accounting, "Centros de costos", Icon.Target, pages.AccountingCostCenters);
        }

        // Consultar el calendario contable usa el mismo permiso que el libro diario.
        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.entries.read"))
        {
            AddEntry(accounting, "Períodos contables", Icon.Calendar, pages.AccountingPeriods);
        }

        var payroll = AddGroup("Nómina", Icon.People);
        if (session.EnabledFeatures.Contains("payroll")
            && (session.Can("payroll.employees.read") || session.Can("payroll.runs.read") || session.Can("payroll.runs.generate")))
        {
            AddEntry(payroll, "Roles y novedades", Icon.People, pages.Payroll);
        }

        var reporting = AddGroup("Reportes", Icon.ChartMultiple);
        if (session.EnabledFeatures.Contains("reporting") && session.Can("reporting.dashboard.read"))
        {
            AddEntry(reporting, "Resumen y reportes", Icon.ChartMultiple, pages.ReportingDashboard);
        }
        if (session.EnabledFeatures.Contains("reporting") && session.Can("reporting.tax.read"))
        {
            AddEntry(reporting, "Anexo ATS", Icon.ChartMultiple, pages.AtsPreview);
        }

        var pending = AddGroup("Próximamente", Icon.MoreHorizontal);
        foreach (var module in FrontendModules.Pending.Where(m => session.EnabledFeatures.Contains(m.FeatureCode)))
        {
            AddEntry(pending, module.Title, Icon.ChevronRight, () => pages.Placeholder(module));
        }

        var settings = AddGroup("Configuración", Icon.Settings);
        if (session.Can("platform.taxpayers.read") || session.Can("platform.tenant.manage") || session.Can("platform.audit.read"))
        {
            AddEntry(settings, "Empresa y auditoría", Icon.Building, pages.CompanySettings);
        }
        if (session.Can("platform.branches.read"))
        {
            AddEntry(settings, "Sucursales", Icon.Home, pages.Branches);
        }
        if (session.Can("platform.users.manage") || session.Can("platform.roles.manage"))
        {
            AddEntry(settings, "Usuarios y roles", Icon.People, pages.MembershipRoles);
        }

        foreach (var emptyGroup in MenuGroups.Where(group => group.Items.Count == 0).ToList())
        {
            MenuGroups.Remove(emptyGroup);
        }

        SelectedItem = MenuItems[0];
    }

    public string TenantName { get; }

    public string UserName { get; }
    public string UserInitials { get; }
    public OperationsDashboardViewModel Dashboard { get; }
    public bool IsDashboard => ReferenceEquals(Content, Dashboard);
    public bool UsesFlatWorkspace => Content is BalanceSheetViewModel;

    public ObservableCollection<MenuGroup> MenuGroups { get; } = [];
    public IEnumerable<MenuGroup> ModuleGroups => MenuGroups.Skip(1);
    public bool HasModuleGroups => MenuGroups.Count > 1;
    public MenuEntry HomeItem => MenuItems[0];

    // Se conserva la colección plana para no romper consumidores existentes del Shell.
    public ObservableCollection<MenuEntry> MenuItems { get; } = [];

    [ObservableProperty]
    public partial MenuEntry? SelectedItem { get; set; }

    [ObservableProperty]
    public partial bool IsDashboardDestination { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsDashboard), nameof(UsesFlatWorkspace))]
    public partial ViewModelBase? Content { get; set; }

    [ObservableProperty]
    public partial string WorkspaceTitle { get; set; } = string.Empty;

    partial void OnSelectedItemChanged(MenuEntry? value)
    {
        foreach (var item in MenuItems)
        {
            item.IsSelected = ReferenceEquals(item, value);
        }

        if (value is not null)
        {
            foreach (var group in ModuleGroups)
            {
                group.IsActive = group.Items.Contains(value);
                group.IsExpanded = group.IsActive;
            }

            IsDashboardDestination = _filteredPage is not null;
            Content = _filteredPage ?? value.Create();
            WorkspaceTitle = value.Title;
        }
    }

    private void OpenDashboardDestination(ViewModelBase page, string menuTitle, string workspaceTitle)
    {
        var target = MenuItems.FirstOrDefault(item => item.Title == menuTitle);
        if (target is null || ReferenceEquals(SelectedItem, target))
        {
            Content = page;
            IsDashboardDestination = true;
        }
        else
        {
            _filteredPage = page;
            try
            {
                SelectedItem = target;
            }
            finally
            {
                _filteredPage = null;
            }
        }

        WorkspaceTitle = workspaceTitle;
    }

    private void OpenCompanySettingsFromDashboard()
    {
        var target = MenuItems.FirstOrDefault(item => item.Title == "Empresa y auditoría");
        if (target is not null)
        {
            SelectedItem = target;
        }
    }

    [RelayCommand]
    private void ReturnHome() => HomeItem.NavigateCommand.Execute(null);

    private static string BuildInitials(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "OX";
        }

        var clean = name.Split('@')[0].Replace('.', ' ').Replace('_', ' ');
        var parts = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "OX",
            1 => parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant(),
            _ => string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0])),
        };
    }

    private MenuGroup AddGroup(string title, Icon icon)
    {
        var group = new MenuGroup(title, icon);
        MenuGroups.Add(group);
        return group;
    }

    private void AddEntry(MenuGroup group, string title, Icon icon, Func<ViewModelBase> create)
    {
        var entry = new MenuEntry(title, icon, create, selected =>
        {
            if (ReferenceEquals(SelectedItem, selected) && WorkspaceTitle != selected.Title)
            {
                Content = selected.Create();
                WorkspaceTitle = selected.Title;
            }
            else
                SelectedItem = selected;
        });
        group.Items.Add(entry);
        MenuItems.Add(entry);
    }

    /// <summary>Vuelve a la lista de empresas autorizadas sin cerrar la sesión.</summary>
    [RelayCommand]
    private Task ChangeTenantAsync() => RunAsync(async () =>
    {
        (Content as OperationsDashboardViewModel)?.Deactivate();
        _session.ClearTenant();
        var profile = await _api.GetMyProfileAsync();
        _pages.Navigator.NavigateTo(_pages.TenantSelection(profile));
    });

    /// <summary>Cierre de sesión local: descarta los tokens y la empresa seleccionada.</summary>
    [RelayCommand]
    private async Task SignOutAsync()
    {
        (Content as OperationsDashboardViewModel)?.Deactivate();
        _session.SignOut();
        await _auth.SignOutAsync(CancellationToken.None);
        _pages.Navigator.NavigateTo(_pages.Login("Sesión cerrada."));
    }
}

/// <summary>Página provisional para módulos aún no implementados por su responsable.</summary>
public sealed class ModulePlaceholderViewModel(FrontendModule module) : ViewModelBase
{
    public string Title => module.Title;

    public string Owner => $"Responsable: {module.Owner} (asignación provisional)";

    public string Summary => module.Summary;
}
