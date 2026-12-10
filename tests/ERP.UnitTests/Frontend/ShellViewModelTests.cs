using System.Net;
using System.Text;
using ERP.Frontend;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;
using FluentIcons.Common;

namespace ERP.UnitTests.Frontend;

public sealed class ShellViewModelTests
{
    private static readonly string[] Features = ["inventory", "sales", "reporting", "accounting", "purchases"];

    private static readonly string[] Permissions =
    [
        "platform.branches.read",
        "platform.users.manage",
        "inventory.products.read",
        "inventory.kardex.read",
        "inventory.categories.read",
        "inventory.units.read",
        "sales.customers.read",
        "sales.invoices.issue",
        "reporting.dashboard.read",
        "accounting.accounts.read",
        "accounting.entries.read",
        "accounting.entries.post",
        "accounting.cost-centers.read",
        "accounting.budgets.read",
        "purchases.suppliers.read",
        "purchases.documents.read",
        "treasury.banks.manage",
    ];

    [Fact]
    public async Task Shell_organiza_el_menu_por_areas_y_navega_sin_duplicar_reportes()
    {
        var viewModel = CreateShell();

        Assert.Equal(
            ["Inicio", "Inventario", "Ventas", "Compras", "Tesorería", "Contabilidad", "Reportes", "Configuración"],
            viewModel.MenuGroups.Select(group => group.Title).ToArray());
        Assert.Equal(
            ["Plan de cuentas", "Cuentas por operación", "Centros de costos", "Períodos contables"],
            viewModel.MenuGroups.Single(group => group.Title == "Contabilidad").Items.TakeLast(4).Select(item => item.Title).ToArray());
        Assert.Single(viewModel.MenuItems, item => item.Title == "Resumen y reportes");
        Assert.Equal("Resumen financiero", viewModel.SelectedItem!.Title);
        var dashboard = Assert.IsType<OperationsDashboardViewModel>(viewModel.Content);
        dashboard.SelectedPeriod = dashboard.Periods[1];

        var branches = viewModel.MenuGroups
            .Single(group => group.Title == "Configuración")
            .Items
            .Single(item => item.Title == "Sucursales");
        branches.NavigateCommand.Execute(null);

        Assert.Same(branches, viewModel.SelectedItem);
        Assert.True(branches.IsSelected);
        Assert.IsType<BranchesViewModel>(viewModel.Content);
        await Assert.IsType<BranchesViewModel>(viewModel.Content).LoadCommand.ExecutionTask!;

        viewModel.HomeItem.NavigateCommand.Execute(null);
        Assert.Same(dashboard, viewModel.Content);
        Assert.Same(dashboard.Periods[1], dashboard.SelectedPeriod);
    }

    [Fact]
    public void Shell_omite_areas_sin_funciones_habilitadas()
    {
        var viewModel = CreateShell(["reporting.dashboard.read"], ["reporting"]);

        Assert.Equal(["Inicio", "Reportes"], viewModel.MenuGroups.Select(group => group.Title).ToArray());
        Assert.DoesNotContain(viewModel.MenuGroups, group => group.Title == "Próximamente");
        Assert.False(Assert.IsType<OperationsDashboardViewModel>(viewModel.Content).HasOperations);
    }

    [Fact]
    public void MenuEntry_ejecuta_la_navegacion_y_conserva_la_pagina()
    {
        var page = new FakeViewModel();
        MenuEntry? selected = null;
        var entry = new MenuEntry("Prueba", Icon.Home, () => page, value => selected = value);

        entry.NavigateCommand.Execute(null);

        Assert.Same(entry, selected);
        Assert.Same(page, entry.Create());
        entry.IsSelected = true;
        Assert.True(entry.IsSelected);
    }

    private static ShellViewModel CreateShell(
        IReadOnlyList<string>? permissions = null,
        IReadOnlyList<string>? features = null)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SetProfile("Ana Administradora");
        session.SelectTenant(Guid.NewGuid(), "Empresa Demo");
        session.SetTenantDetails(permissions ?? Permissions, features ?? Features);

        var api = new ErpApiClient(new HttpClient(new EmptyJsonHandler())
        {
            BaseAddress = new Uri("https://api.test/"),
        });
        var auth = new StubAuth();
        var pages = new PageFactory(
            api,
            session,
            auth);
        var tenant = new CurrentTenant(
            session.TenantId!.Value,
            session.TenantName!,
            "Active",
            [.. session.EnabledFeatures],
            [.. session.Permissions]);

        return new ShellViewModel(session, pages, tenant, auth, api);
    }

    private sealed class FakeViewModel : ViewModelBase;

    private sealed class StubAuth : IAuthenticationService
    {
        public bool IsAuthenticated => true;

        public event EventHandler<SessionEndedEventArgs>? SessionEnded
        {
            add { }
            remove { }
        }

        public Task<SignInResult> SignInAsync(string email, string password, CancellationToken cancellationToken) => Task.FromResult(SignInResult.Success);

        public Task SignOutAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class EmptyJsonHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", Encoding.UTF8, "application/json"),
            });
    }
}
