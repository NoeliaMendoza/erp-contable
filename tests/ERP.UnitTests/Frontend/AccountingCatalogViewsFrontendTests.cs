using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Accounting.Views;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>Plan de cuentas, cuentas por operación y períodos dibujados con datos: tabla, estados y formulario lateral.</summary>
public sealed class AccountingCatalogViewsFrontendTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static ErpApiClient Api(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        new(new HttpClient(new OperationsDashboardFrontendTests.StubHandler(responder)) { BaseAddress = new Uri("https://api.test/") });

    private static HttpResponseMessage Json<T>(T value) =>
        OperationsDashboardFrontendTests.Json(HttpStatusCode.OK, JsonSerializer.Serialize(value, Web));

    private static SessionState Session(params string[] permissions)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(OperationsDashboardFrontendTests.TenantId, "Comercial Andina Demo S.A.");
        session.SetTenantDetails(permissions, ["accounting"]);
        return session;
    }

    private static readonly AccountItem[] Chart =
    [
        new(Guid.NewGuid(), "1", "Activo", "Asset", "Debit", null, false, true),
        new(Guid.NewGuid(), "1.1.01", "Caja", "Asset", "Debit", null, true, true),
        new(Guid.NewGuid(), "1.1.02", "Bancos", "Asset", "Debit", null, true, false),
    ];

    private static async Task<Window> ShowAsync(Control view, Func<bool> loaded)
    {
        var window = HeadlessUi.Show(view, 1366, 900);
        await HeadlessUi.WaitUntilAsync(loaded);
        HeadlessUi.Render(window);
        return window;
    }

    [Fact]
    public async Task Plan_de_cuentas_muestra_uso_estado_y_formulario_lateral()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var vm = new AccountsViewModel(new AccountingApi(Api(_ => Json(new PagedResult<AccountItem>(Chart, 3, 1, 20)))),
                Session("accounting.accounts.read", "accounting.accounts.write"));
            var window = await ShowAsync(new AccountsView { DataContext = vm }, () => vm.Accounts.Count == 3 && !vm.IsBusy);

            Assert.Equal(["Grupo", "Movimiento", "Movimiento"], vm.Accounts.Select(a => a.UsageLabel));
            Assert.Equal(["Desactivar", "Desactivar", "Activar"], vm.Accounts.Select(a => a.ToggleLabel));
            window.Close();
        });
    }

    [Fact]
    public async Task Cuentas_por_operacion_marcan_las_que_hay_que_revisar()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            PostingAccountItem[] functions =
            [
                new("Cash", Chart[1].Id, "1.1.01", "Caja", true, true, true, null),
                new("Revenue", null, null, null, null, null, false, null),
                new("Inventory", Chart[2].Id, "1.1.02", "Bancos", false, true, false, null),
            ];
            var api = Api(request => request.RequestUri!.AbsolutePath.Contains("posting-accounts", StringComparison.Ordinal)
                ? Json(functions)
                : Json(new PagedResult<AccountItem>(Chart, 3, 1, 100)));
            var vm = new PostingAccountsViewModel(new PostingAccountsApi(api), new AccountingApi(api),
                Session("accounting.accounts.read", "accounting.posting-map.write"));
            var window = await ShowAsync(new PostingAccountsView { DataContext = vm }, () => vm.Functions.Count == 3 && !vm.IsBusy);

            Assert.Equal([false, false, true], vm.Functions.Select(f => f.NeedsAttention));
            Assert.Equal("1 de 3 funciones listas para contabilizar.", vm.ReadinessLabel);
            window.Close();
        });
    }

    [Fact]
    public async Task Periodos_muestran_estado_e_historial()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            AccountingPeriodItem[] periods =
            [
                new(Guid.NewGuid(), "2026-12", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), "Open", DateTimeOffset.UtcNow, null, null, null),
                new(Guid.NewGuid(), "2026-11", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), "Closed", DateTimeOffset.UtcNow,
                    DateTimeOffset.UtcNow, null, "Cierre mensual"),
            ];
            var api = Api(request => request.RequestUri!.AbsolutePath.EndsWith("/history", StringComparison.Ordinal)
                ? Json(new[] { new AccountingPeriodEventItem(Guid.NewGuid(), periods[1].Id, "Closed", "Cierre mensual", DateTimeOffset.UtcNow, null) })
                : Json(new PagedResult<AccountingPeriodItem>(periods, 2, 1, 20)));
            var vm = new PeriodsViewModel(new PeriodsApi(api), Session("accounting.periods.read", "accounting.periods.close"));
            var window = await ShowAsync(new PeriodsView { DataContext = vm }, () => vm.Periods.Count == 2 && !vm.IsBusy);
            vm.ShowHistoryCommand.Execute(vm.Periods[1]);
            await HeadlessUi.WaitUntilAsync(() => vm.History.Count == 1 && !vm.IsBusy);
            HeadlessUi.Render(window);
            window.Close();

            Assert.Equal("No registrado", vm.History[0].UserLabel);
        });
    }
}
