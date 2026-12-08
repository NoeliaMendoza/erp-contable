using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Shell;

public sealed partial class MenuEntry : ObservableObject
{
    private readonly Func<ViewModelBase> _create;

    public MenuEntry(string title, string glyph, Func<ViewModelBase> create, Action<MenuEntry> select)
    {
        Title = title;
        Glyph = glyph;
        _create = create;
        NavigateCommand = new RelayCommand(() => select(this));
    }

    public string Title { get; }

    public string Glyph { get; }

    public ICommand NavigateCommand { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public ViewModelBase Create() => _create();
}

public sealed partial class MenuGroup(string title, string glyph) : ObservableObject
{
    public string Title { get; } = title;

    public string Glyph { get; } = glyph;

    public ObservableCollection<MenuEntry> Items { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;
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

    public ShellViewModel(SessionState session, PageFactory pages, CurrentTenant tenant, IAuthenticationService auth, ErpApiClient api)
    {
        _session = session;
        _pages = pages;
        _pages.OpenShellPage = page => Content = page;
        _auth = auth;
        _api = api;
        TenantName = tenant.Name;
        UserName = session.DisplayName ?? session.UserEmail ?? string.Empty;

        var home = AddGroup("Inicio", "⌂");
        AddEntry(home, "Resumen", "⌂", pages.Dashboard);

        var platform = AddGroup("Plataforma", "⚙");
        if (session.Can("platform.branches.read"))
        {
            AddEntry(platform, "Sucursales", "⌂", pages.Branches);
        }

        if (session.Can("platform.users.manage") || session.Can("platform.roles.manage"))
        {
            AddEntry(platform, "Usuarios y roles", "♙", pages.MembershipRoles);
        }

        var inventory = AddGroup("Inventario", "▦");
        if (session.EnabledFeatures.Contains("inventory"))
        {
            if (session.Can("inventory.products.read"))
            {
                AddEntry(inventory, "Productos y servicios", "□", pages.InventoryProducts);
            }

            if (session.Can("inventory.kardex.read"))
            {
                AddEntry(inventory, "Existencias", "▤", pages.InventoryStock);
            }

            if (session.Can("inventory.categories.read"))
            {
                AddEntry(inventory, "Categorías", "◇", pages.InventoryCategories);
            }

            if (session.Can("inventory.pricelists.read"))
            {
                AddEntry(inventory, "Listas de precios", "¤", pages.InventoryPriceLists);
            }

            if (session.Can("inventory.units.read"))
            {
                AddEntry(inventory, "Unidades", "◌", pages.InventoryUnits);
            }
        }

        var sales = AddGroup("Ventas", "↗");
        if (session.EnabledFeatures.Contains("sales"))
        {
            if (session.Can("sales.customers.read"))
            {
                AddEntry(sales, "Clientes", "♙", pages.Customers);
            }

            if (session.Can("sales.invoices.issue") || session.Can("sales.invoices.read"))
            {
                AddEntry(sales, "Ventas", "↗", pages.Sales);
            }
        }

        var purchases = AddGroup("Compras", "▣");
        if (session.EnabledFeatures.Contains("purchases") && session.Can("purchases.suppliers.read"))
        {
            AddEntry(purchases, "Proveedores", "♙", pages.PurchaseSuppliers);
        }

        if (session.EnabledFeatures.Contains("purchases")
            && (session.Can("purchases.documents.read") || session.Can("purchases.documents.register")))
        {
            AddEntry(purchases, "Compras", "▣", pages.Purchases);
        }

        if (session.EnabledFeatures.Contains("purchases") && session.Can("purchases.documents.read"))
        {
            AddEntry(purchases, "Cuentas por pagar", "▤", pages.PurchasePayables);
        }

        var treasury = AddGroup("Tesorería", "¤");
        if (session.EnabledFeatures.Contains("purchases") && session.Can("treasury.banks.manage"))
        {
            AddEntry(treasury, "Conciliación bancaria", "⇄", pages.PurchaseBankTreasury);
        }

        var reporting = AddGroup("Reportes", "◫");
        if (session.EnabledFeatures.Contains("reporting") && session.Can("reporting.tax.read"))
        {
            AddEntry(reporting, "Anexo ATS", "◫", pages.AtsPreview);
        }
        if (session.EnabledFeatures.Contains("reporting") && session.Can("reporting.dashboard.read"))
        {
            AddEntry(reporting, "Resumen y reportes", "◫", pages.ReportingDashboard);
        }

        var accounting = AddGroup("Contabilidad", "∑");
        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.accounts.read"))
        {
            AddEntry(accounting, "Plan de cuentas", "▤", pages.AccountingAccounts);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.entries.read"))
        {
            AddEntry(accounting, "Libro diario", "▥", pages.AccountingJournal);
            AddEntry(accounting, "Libro mayor", "▥", pages.AccountingGeneralLedger);
            AddEntry(accounting, "Balance de comprobación", "▤", pages.AccountingTrialBalance);
            AddEntry(accounting, "Estado de resultados", "◒", pages.AccountingIncomeStatement);
            AddEntry(accounting, "Situación financiera", "◓", pages.AccountingBalanceSheet);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.entries.post"))
        {
            AddEntry(accounting, "Asiento manual", "✎", pages.AccountingManualJournal);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.cost-centers.read"))
        {
            AddEntry(accounting, "Centros de costos", "⌗", pages.AccountingCostCenters);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.budgets.read"))
        {
            AddEntry(accounting, "Presupuesto y ejecución", "▥", pages.AccountingBudgets);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.accounts.read"))
        {
            AddEntry(accounting, "Cuentas por operación", "↳", pages.AccountingPostingAccounts);
        }

        // Consultar el calendario contable usa el mismo permiso que el libro diario.
        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.entries.read"))
        {
            AddEntry(accounting, "Períodos contables", "◷", pages.AccountingPeriods);
        }

        if (session.EnabledFeatures.Contains("accounting") && session.Can("accounting.fixed-assets.read"))
        {
            AddEntry(accounting, "Activos fijos", "▤", pages.AccountingFixedAssets);
        }

        var pending = AddGroup("Próximamente", "…");
        foreach (var module in FrontendModules.Pending.Where(m => session.EnabledFeatures.Contains(m.FeatureCode)))
        {
            AddEntry(pending, module.Title, "•", () => pages.Placeholder(module));
        }

        foreach (var emptyGroup in MenuGroups.Where(group => group.Items.Count == 0).ToList())
        {
            MenuGroups.Remove(emptyGroup);
        }

        SelectedItem = MenuItems[0];
    }

    public string TenantName { get; }

    public string UserName { get; }

    public ObservableCollection<MenuGroup> MenuGroups { get; } = [];

    // Se conserva la colección plana para no romper consumidores existentes del Shell.
    public ObservableCollection<MenuEntry> MenuItems { get; } = [];

    [ObservableProperty]
    public partial MenuEntry? SelectedItem { get; set; }

    [ObservableProperty]
    public partial ViewModelBase? Content { get; set; }

    partial void OnSelectedItemChanged(MenuEntry? value)
    {
        foreach (var item in MenuItems)
        {
            item.IsSelected = ReferenceEquals(item, value);
        }

        if (value is not null)
        {
            Content = value.Create();
        }
    }

    private MenuGroup AddGroup(string title, string glyph)
    {
        var group = new MenuGroup(title, glyph);
        MenuGroups.Add(group);
        return group;
    }

    private void AddEntry(MenuGroup group, string title, string glyph, Func<ViewModelBase> create)
    {
        var entry = new MenuEntry(title, glyph, create, selected => SelectedItem = selected);
        group.Items.Add(entry);
        MenuItems.Add(entry);
    }

    /// <summary>Vuelve a la lista de empresas autorizadas sin cerrar la sesión.</summary>
    [RelayCommand]
    private Task ChangeTenantAsync() => RunAsync(async () =>
    {
        _session.ClearTenant();
        var profile = await _api.GetMyProfileAsync();
        _pages.Navigator.NavigateTo(_pages.TenantSelection(profile));
    });

    /// <summary>Cierre de sesión local: descarta los tokens y la empresa seleccionada.</summary>
    [RelayCommand]
    private async Task SignOutAsync()
    {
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
