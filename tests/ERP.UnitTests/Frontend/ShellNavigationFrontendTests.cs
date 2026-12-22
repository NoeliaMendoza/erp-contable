using System.Globalization;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;
using static ERP.UnitTests.Frontend.OperationsDashboardFrontendTests;

namespace ERP.UnitTests.Frontend;

public sealed class ShellNavigationFrontendTests
{
    private static readonly string[] AllPermissions =
    [
        "accounting.accounts.read", "accounting.budgets.read", "accounting.entries.post", "accounting.entries.read",
        "accounting.fixed-assets.read", "inventory.categories.read", "inventory.kardex.read", "inventory.movements.register",
        "inventory.pricelists.read", "inventory.products.read", "inventory.units.read", "platform.audit.read",
        "inventory.production.read", "inventory.production.write", "inventory.production.complete", "inventory.production.cancel",
        "payroll.employees.read", "payroll.concepts.read", "payroll.concepts.write", "payroll.novelties.read",
        "payroll.novelties.write", "payroll.runs.read", "payroll.runs.generate", "payroll.runs.post", "payroll.obligations.read",
        "platform.branches.read", "platform.roles.manage", "platform.taxpayers.read", "platform.tenant.manage",
        "platform.users.manage", "purchases.documents.read", "purchases.documents.register", "purchases.suppliers.read",
        "reporting.dashboard.read", "reporting.tax.read", "sales.customers.read", "sales.invoices.issue",
        "sales.invoices.read", "treasury.banks.manage", "sales.proformas.read", "sales.receivables.read",
    ];

    private static readonly string[] AllFeatures = ["inventory", "sales", "purchases", "accounting", "reporting", "treasury", "payroll"];

    private sealed class Navigator : INavigator
    {
        public ViewModelBase? Current { get; private set; }
        public void NavigateTo(ViewModelBase page) => Current = page;
    }

    private static (ShellViewModel Shell, SessionState Session, Navigator Navigator) CreateShell(string userEmail = "ana.admin@demo.local")
    {
        var session = new SessionState();
        session.SignIn(userEmail);
        session.SetProfile(userEmail);
        session.SelectTenant(TenantId, "Comercial Andina Demo S.A.");
        session.SetTenantDetails(AllPermissions, AllFeatures);
        var responder = FrontendFixtures.Create();
        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/api/v1/me"
                ? Json(System.Net.HttpStatusCode.OK, $$"""{ "userId": "{{Guid.NewGuid()}}", "email": "{{userEmail}}", "displayName": "Ana", "memberships": [] }""")
                : responder(request)),
        };
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var navigator = new Navigator();
        var pages = new PageFactory(api, session, new StubAuth(), realtime: null) { Navigator = navigator };
        var tenant = new CurrentTenant(TenantId, "Comercial Andina Demo S.A.", "Active", AllFeatures, AllPermissions);
        return (new ShellViewModel(session, pages, tenant, new StubAuth(), api), session, navigator);
    }

    [Fact]
    public void Con_todos_los_permisos_cada_opcion_del_menu_abre_su_pantalla()
    {
        var (shell, _, _) = CreateShell();
        var entries = shell.MenuGroups.SelectMany(group => group.Items).ToList();
        Assert.Contains(entries, entry => entry.Title == "Listas de precios");
        Assert.Contains(entries, entry => entry.Title == "Activos fijos");
        Assert.Contains(entries, entry => entry.Title == "Anexo ATS");
        Assert.Contains(entries, entry => entry.Title == "Producción");
        Assert.Contains(entries, entry => entry.Title == "Roles y novedades");
        Assert.Contains(entries, entry => entry.Title == "Facturas electrónicas SRI");

        foreach (var entry in entries)
        {
            entry.NavigateCommand.Execute(null);
            Assert.NotNull(shell.Content);
            Assert.Equal(entry.Title, shell.WorkspaceTitle);
        }

        shell.ReturnHomeCommand.Execute(null);
        Assert.True(shell.IsDashboard);
        shell.Dashboard.OpenCompanySettings!.Invoke();
        Assert.Equal("Empresa y auditoría", shell.WorkspaceTitle);
    }

    [Theory]
    [InlineData("ana.admin@demo.local", "AA")]
    [InlineData("ana@demo.local", "AN")]
    [InlineData("...", "OX")]
    public void Iniciales_del_usuario_se_toman_del_correo(string email, string initials)
    {
        Assert.Equal(initials, CreateShell(email).Shell.UserInitials);
    }

    [Fact]
    public async Task Cambiar_de_empresa_y_cerrar_sesion_vuelven_a_la_seleccion_y_al_acceso()
    {
        var (shell, session, navigator) = CreateShell();

        await shell.ChangeTenantCommand.ExecuteAsync(null);
        Assert.IsType<TenantSelectionViewModel>(navigator.Current);
        Assert.Null(session.TenantId);

        await shell.SignOutCommand.ExecuteAsync(null);
        var login = Assert.IsType<LoginViewModel>(navigator.Current);
        Assert.Equal("Sesión cerrada.", login.Notice);
    }

    [Fact]
    public void Modulo_pendiente_muestra_responsable_y_resumen()
    {
        var placeholder = new ModulePlaceholderViewModel(new FrontendModule("payroll", "Nómina", "Equipo LCS", "Roles de pago"));

        Assert.Equal("Nómina", placeholder.Title);
        Assert.Equal("Responsable: Equipo LCS (asignación provisional)", placeholder.Owner);
        Assert.Equal("Roles de pago", placeholder.Summary);
    }

    [Theory]
    [InlineData("sales", "sale", "Ventas, venta")]
    [InlineData("purchases", "receipt", "Compras, recepción de compra")]
    [InlineData("accounting", "manual", "Contabilidad, asiento manual")]
    [InlineData("inventory", "adjustment", "Inventario, ajuste de inventario")]
    [InlineData("treasury", "payment", "Tesorería, pago")]
    [InlineData("production", "consumption", "Producción, consumo")]
    [InlineData("sales", "invoice", "Ventas, factura")]
    [InlineData("sales", "collection", "Ventas, cobro")]
    [InlineData("inventory", "stock-return", "Inventario, devolución")]
    [InlineData("sales", "partial-reversal", "Ventas, corrección parcial")]
    [InlineData("sales", "reversal", "Ventas, reverso")]
    [InlineData("accounting", "fixed-asset-depreciation", "Contabilidad, depreciación de activos")]
    [InlineData("accounting", "fixed-asset-disposal", "Contabilidad, baja de activo")]
    [InlineData("otro", "documento", "otro, documento")]
    public void Origen_del_asiento_se_describe_en_espanol(string module, string documentType, string expected)
    {
        Assert.Equal(expected, JournalSourceText.Describe(module, documentType));
    }

    [Theory]
    [InlineData("Confirmed", "Confirmadas")]
    [InlineData("Draft", "Borradores")]
    [InlineData("Todos", "Todos los estados")]
    [InlineData(null, "Todos los estados")]
    [InlineData("Voided", "Voided")]
    public void Estado_de_venta_se_muestra_en_espanol(string? status, string expected)
    {
        Assert.Equal(expected, SalesViewModel.SaleStatusLabel.Convert(status, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Proforma_valida_permiso_cliente_lineas_y_vigencia()
    {
        var reader = new SessionState();
        reader.SignIn("lector@demo.local");
        reader.SelectTenant(TenantId, "Comercial Andina Demo S.A.");
        reader.SetTenantDetails(["sales.invoices.read"], ["sales"]);
        var api = new ErpApiClient(new HttpClient(new StubHandler(FrontendFixtures.Create())) { BaseAddress = new Uri("https://api.test/") });
        var readOnly = new SalesViewModel(new SalesApi(api), new InventoryApi(api), reader);
        await readOnly.CreateProformaCommand.ExecuteAsync(null);
        Assert.Equal("No tiene permiso para crear proformas.", readOnly.ErrorMessage);

        var writer = new SessionState();
        writer.SignIn("ana.admin@demo.local");
        writer.SelectTenant(TenantId, "Comercial Andina Demo S.A.");
        writer.SetTenantDetails(["sales.invoices.read", "sales.proformas.write", "sales.proformas.read", "sales.customers.read", "inventory.products.read"], ["sales", "inventory"]);
        var sales = new SalesViewModel(new SalesApi(api), new InventoryApi(api), writer);
        await sales.CreateProformaCommand.ExecuteAsync(null);
        Assert.Equal("Seleccione un cliente registrado.", sales.ErrorMessage);

        for (var i = 0; i < 100 && sales.Customers.Count == 0; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        sales.SelectedCustomer = sales.Customers.FirstOrDefault();
        Assert.NotNull(sales.SelectedCustomer);
        await sales.CreateProformaCommand.ExecuteAsync(null);
        Assert.Equal("Agregue al menos una línea a la proforma.", sales.ErrorMessage);

        sales.AddLineCommand.Execute(null);
        Assert.StartsWith("Seleccione un producto", sales.ErrorMessage, StringComparison.Ordinal);
        await sales.ConsultSuggestedPriceCommand.ExecuteAsync(null);
        await sales.ConsultStockCommand.ExecuteAsync(null);
        await sales.ClearSalesSearchCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, sales.SearchText);
    }

    [Fact]
    public async Task Productos_buscan_filtran_y_paginan()
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(TenantId, "Comercial Andina Demo S.A.");
        session.SetTenantDetails(["inventory.products.read", "inventory.products.write", "inventory.categories.read"], ["inventory"]);
        var api = new ErpApiClient(new HttpClient(new StubHandler(FrontendFixtures.Create())) { BaseAddress = new Uri("https://api.test/") });
        var products = new ERP.Frontend.Modules.Inventory.ViewModels.ProductsViewModel(new InventoryApi(api), session);
        for (var i = 0; i < 100 && products.Products.Count == 0; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.NotEmpty(products.Products);
        Assert.StartsWith("Página 1 de", products.PageLabel, StringComparison.Ordinal);
        Assert.False(products.HasMultiplePages);

        products.Search = "agenda";
        await products.SearchNowCommand.ExecuteAsync(null);
        await products.ClearSearchCommand.ExecuteAsync(null);
        Assert.Null(products.Search);
        products.IncludeInactive = true;
        await products.ClearFiltersCommand.ExecuteAsync(null);
        Assert.False(products.IncludeInactive);
        await products.NextPageCommand.ExecuteAsync(null);
        await products.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(1, products.Page);
    }
}
