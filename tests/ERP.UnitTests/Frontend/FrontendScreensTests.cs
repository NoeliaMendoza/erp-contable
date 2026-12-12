using System.Net;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Accounting.Views;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Modules.Platform.Views;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Modules.Sales.Views;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Controls;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;
using static ERP.UnitTests.Frontend.OperationsDashboardFrontendTests;

namespace ERP.UnitTests.Frontend;

/// <summary>Recorre las pantallas con datos ficticios, actualización en tiempo real y diálogos de confirmación.</summary>
public sealed class FrontendScreensTests
{
    private static readonly string[] Permissions =
    [
        "inventory.categories.write", "inventory.units.write", "inventory.pricelists.write", "inventory.products.read",
        "inventory.products.write", "inventory.categories.read", "inventory.kardex.read", "inventory.stock.adjust",
        "inventory.pricelists.read", "inventory.stock.read", "sales.customers.write", "sales.customers.read",
        "sales.invoices.read", "sales.invoices.issue", "sales.proformas.read", "sales.proformas.write",
        "sales.orders.read", "sales.receivables.read", "accounting.journal.read", "platform.users.manage",
    ];

    private sealed class Backend
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _fixtures = FrontendFixtures.Create();

        public bool Fail { get; set; }
        public int Requests { get; private set; }

        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            Requests++;
            return Fail && request.Method == HttpMethod.Get
                ? Json(HttpStatusCode.ServiceUnavailable, """{ "title": "Servicio no disponible", "status": 503 }""")
                : _fixtures(request);
        }
    }

    private static (ErpApiClient Api, SessionState Session) Api(Backend backend)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(TenantId, "Comercial Andina Demo S.A.");
        session.SetTenantDetails(Permissions, ["inventory", "sales", "accounting"]);
        var handler = new SessionHeadersHandler(session) { InnerHandler = new StubHandler(backend.Respond) };
        return (new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }), session);
    }

    public static TheoryData<string> InventoryScreens => ["unidades", "categorias", "existencias", "listas", "productos"];

    [Theory]
    [MemberData(nameof(InventoryScreens))]
    public async Task Pantallas_de_inventario_se_actualizan_en_tiempo_real_y_avisan_la_reconexion(string screen)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var backend = new Backend();
            var (api, session) = Api(backend);
            var inventory = new InventoryApi(api);
            var realtime = new OperationsDashboardTrendTests.FakeRealtime();
            var live = new InventoryLiveRefresh(realtime, TenantId);
            (UserControl View, object Model) page = screen switch
            {
                "unidades" => (new UnitsView(), new UnitsViewModel(inventory, session, live)),
                "categorias" => (new CategoriesView(), new CategoriesViewModel(inventory, session, live)),
                "existencias" => (new StockView(), new StockViewModel(inventory, true, false, null, live)),
                "listas" => (new PriceListsView(), new PriceListsViewModel(inventory, session, live)),
                _ => (new ProductsView(), new ProductsViewModel(inventory, session, live)),
            };
            page.View.DataContext = page.Model;
            var window = HeadlessUi.Show(page.View);
            await HeadlessUi.WaitUntilAsync(() => realtime.Connected is not null);
            HeadlessUi.Render(window);

            realtime.Connected!(true);
            await HeadlessUi.SettleAsync(50);
            var before = backend.Requests;
            realtime.Changed!("sales");
            realtime.Changed!("inventory");
            await HeadlessUi.WaitUntilAsync(() => backend.Requests > before);

            backend.Fail = true;
            realtime.Changed!("inventory");
            await HeadlessUi.WaitUntilAsync(() => live.ConnectionWarning == "Sincronización pendiente");
            backend.Fail = false;

            realtime.Connected!(false);
            await HeadlessUi.WaitUntilAsync(() => live.ConnectionWarning == "Reconectando…");

            var watches = realtime.Watches;
            page.View.DataContext = page.Model;
            page.View.DataContext = null;
            page.View.DataContext = page.Model;
            await HeadlessUi.WaitUntilAsync(() => realtime.Watches > watches);
            HeadlessUi.Render(window);

            window.Close();
            await HeadlessUi.WaitUntilAsync(() => live.ConnectionWarning is null);
            live.Dispose();
        });
    }

    public static TheoryData<string, string> LiveScreens => new()
    {
        { "empresa", "platform" },
        { "sucursales", "platform" },
        { "roles", "platform" },
        { "reportes", "sales" },
        { "reportes", "purchases" },
    };

    [Theory]
    [MemberData(nameof(LiveScreens))]
    public async Task Pantallas_sin_boton_actualizar_se_recargan_por_websocket(string screen, string area)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var backend = new Backend();
            var (api, session) = Api(backend);
            var realtime = new OperationsDashboardTrendTests.FakeRealtime();
            var pages = new PageFactory(api, session, new StubAuth(), realtime);
            (UserControl View, object Model) page = screen switch
            {
                "empresa" => (new DashboardView(), pages.CompanySettings()),
                "sucursales" => (new BranchesView(), pages.Branches()),
                "roles" => (new MembershipRolesView(), pages.MembershipRoles()),
                _ => (new ERP.Frontend.Modules.Reporting.Views.ReportingDashboardView(), pages.ReportingDashboard()),
            };
            page.View.DataContext = page.Model;
            var window = HeadlessUi.Show(page.View);
            await HeadlessUi.WaitUntilAsync(() => realtime.Connected is not null);
            HeadlessUi.Render(window);

            Assert.DoesNotContain(page.View.GetVisualDescendants().OfType<Button>(), button =>
                button.Content is "Actualizar" || button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Actualizar"));

            // Al conectarse recarga una vez, por si algo cambió mientras no había canal.
            var loaded = backend.Requests;
            realtime.Connected!(true);
            await HeadlessUi.WaitUntilAsync(() => backend.Requests > loaded);
            await HeadlessUi.SettleAsync(400);
            var before = backend.Requests;
            realtime.Changed!("otra-area");
            await HeadlessUi.SettleAsync(400);
            Assert.Equal(before, backend.Requests);

            realtime.Changed!(area);
            await HeadlessUi.WaitUntilAsync(() => backend.Requests > before);
            window.Close();
        });
    }

    [Fact]
    public async Task Sin_canal_en_tiempo_real_la_pantalla_no_observa_cambios()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (api, session) = Api(new Backend());
            var live = new InventoryLiveRefresh();
            var view = new UnitsView { DataContext = new UnitsViewModel(new InventoryApi(api), session, live) };
            var window = HeadlessUi.Show(view);
            await HeadlessUi.SettleAsync();
            Assert.Null(live.ConnectionWarning);
            window.Close();
        });
    }

    public static TheoryData<string, bool> StatusChanges => new()
    {
        { "productos", true },
        { "productos", false },
        { "listas", true },
        { "clientes", true },
        { "clientes", false },
    };

    [Theory]
    [MemberData(nameof(StatusChanges))]
    public async Task Cambiar_estado_pide_confirmacion_en_un_dialogo(string screen, bool confirm)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var backend = new Backend();
            var (api, session) = Api(backend);
            var inventory = new InventoryApi(api);
            (UserControl View, Func<object?> Item) page;
            switch (screen)
            {
                case "productos":
                    var products = new ProductsViewModel(inventory, session);
                    page = (new ProductsView { DataContext = products }, () => products.Products.FirstOrDefault());
                    break;
                case "listas":
                    var lists = new PriceListsViewModel(inventory, session);
                    page = (new PriceListsView { DataContext = lists }, () => lists.PriceLists.FirstOrDefault());
                    break;
                default:
                    var customers = new CustomersViewModel(new SalesApi(api), session, inventory);
                    page = (new CustomersView { DataContext = customers }, () => customers.Customers.FirstOrDefault());
                    break;
            }

            var window = HeadlessUi.Show(page.View);
            await HeadlessUi.WaitUntilAsync(() => page.Item() is not null);
            HeadlessUi.Render(window);

            var button = new Button { DataContext = page.Item() };
            var host = new StackPanel();
            host.Children.Add(button);
            var holder = new Window { Content = host };
            holder.Show();
            var openBefore = window.OwnedWindows.Count + holder.OwnedWindows.Count;

            page.View.GetType()
                .GetMethod("ChangeStatus", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(page.View, [button, new RoutedEventArgs()]);

            await HeadlessUi.WaitUntilAsync(() => holder.OwnedWindows.Count > 0);
            var dialog = Assert.IsType<InventoryStatusDialog>(holder.OwnedWindows[0]);
            HeadlessUi.Render(dialog);
            var requests = backend.Requests;
            dialog.FindControl<Button>(confirm ? "ConfirmButton" : "CancelButton")!
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessUi.WaitUntilAsync(() => holder.OwnedWindows.Count == 0);
            if (confirm)
            {
                await HeadlessUi.WaitUntilAsync(() => backend.Requests > requests);
            }

            Assert.Equal(0, openBefore);
            holder.Close();
            window.Close();
        });
    }

    [Fact]
    public async Task Libro_diario_detalle_de_venta_y_controles_compartidos_responden_en_pantalla()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var backend = new Backend();
            var (api, session) = Api(backend);

            var journal = new JournalViewModel(new JournalApi(api));
            var journalView = new JournalView { DataContext = journal };
            var window = HeadlessUi.Show(journalView);
            await HeadlessUi.WaitUntilAsync(() => journal.BookEntries.Count > 0);
            HeadlessUi.Render(window);
            journalView.GetType()
                .GetMethod("ExportExcel", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(journalView, [null, new RoutedEventArgs()]);
            await HeadlessUi.SettleAsync(300);
            journalView.DataContext = null;
            journalView.GetType()
                .GetMethod("ExportExcel", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(journalView, [null, new RoutedEventArgs()]);

            var sales = new SalesApi(api);
            var saleId = Guid.NewGuid();
            var back = false;
            var detail = new SaleDetailViewModel(sales, saleId, () => back = true);
            window.Content = new SaleDetailView { DataContext = detail };
            await HeadlessUi.SettleAsync();
            HeadlessUi.Render(window);
            detail.BackCommand.Execute(null);
            Assert.True(back);
            window.Content = null;

            var searched = 0;
            var search = new SearchBox { SearchCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(() => searched++) };
            var pager = new PaginationBar();
            var feedback = new FeedbackBar();
            var panel = new StackPanel();
            panel.Children.Add(search);
            panel.Children.Add(pager);
            panel.Children.Add(feedback);
            window.Content = panel;
            HeadlessUi.Render(window);
            search.FindControl<TextBox>("Input")!.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal(1, searched);
            search.PlaceholderText = "Buscar artículo";
            search.SearchText = "agenda";
            search.ClearCommand = null;
            Assert.Equal("agenda", search.SearchText);

            pager.TotalPages = 3;
            pager.CurrentPage = 2;
            pager.CanGoNext = true;
            pager.CanGoPrevious = true;
            Assert.True(pager.FindControl<Control>("Bar")!.IsVisible);
            pager.TotalPages = 1;
            Assert.False(pager.FindControl<Control>("Bar")!.IsVisible);

            Assert.False(feedback.IsVisible);
            feedback.IsBusy = true;
            Assert.True(feedback.IsVisible);
            feedback.IsBusy = false;
            feedback.ErrorMessage = "Falló";
            feedback.SuccessMessage = "Listo";
            feedback.RetryCommand = null;
            Assert.True(feedback.IsVisible);
            HeadlessUi.Render(window);
            window.Close();
        });
    }

    [Fact]
    public async Task Ventana_principal_muestra_inicio_y_acceso()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var shell = CreateShell(RespondHealthy);
            var shellView = new ShellView { DataContext = shell };
            var window = HeadlessUi.Show(shellView);
            await HeadlessUi.SettleAsync(300);
            HeadlessUi.Render(window);
            shell.Dashboard.OpenSalesCommand.Execute(null);
            await HeadlessUi.SettleAsync();
            HeadlessUi.Render(window);
            shell.ReturnHomeCommand.Execute(null);
            HeadlessUi.Render(window);

            var session = new SessionState();
            var api = new ErpApiClient(new HttpClient(new StubHandler(RespondHealthy)) { BaseAddress = new Uri("https://api.test/") });
            var pages = new PageFactory(api, session, new StubAuth(), realtime: null);
            window.Content = new LoginView { DataContext = pages.Login() };
            await HeadlessUi.SettleAsync();
            HeadlessUi.Render(window);
            window.Close();
        });
    }
}
