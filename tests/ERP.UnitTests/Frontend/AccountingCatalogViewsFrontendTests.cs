using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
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

            // Las cuentas de grupo se leen en negrita; las de movimiento, no.
            var names = window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("table-row"))
                .Select(row => row.GetVisualDescendants().OfType<TextBlock>().First(t => Grid.GetColumn(t) == 1))
                .ToDictionary(t => t.Text!, t => t.FontWeight, StringComparer.Ordinal);
            Assert.Equal(Avalonia.Media.FontWeight.Bold, names["Activo"]);
            Assert.NotEqual(Avalonia.Media.FontWeight.Bold, names["Caja"]);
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

    private static readonly CostCenterItem[] Centers =
    [
        new(Guid.NewGuid(), "ADM", "Administración", true, DateTimeOffset.UtcNow, null, null, null),
        new(Guid.NewGuid(), "SUC-N", "Sucursal norte", false, DateTimeOffset.UtcNow, null, null, null),
    ];

    [Fact]
    public async Task Centros_de_costo_muestran_estado_y_cambian_con_el_filtro()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var urls = new List<string>();
            var vm = new CostCentersViewModel(new BudgetApi(Api(request =>
            {
                urls.Add(request.RequestUri!.Query);
                return Json(new PagedResult<CostCenterItem>(Centers, 2, 1, 20));
            })), Session("accounting.cost-centers.read", "accounting.cost-centers.write"));
            var window = await ShowAsync(new CostCentersView { DataContext = vm }, () => vm.Centers.Count == 2 && !vm.IsBusy);

            Assert.Equal(2, vm.TotalCount);
            Assert.Equal("Nuevo centro de costo", vm.FormTitle);
            Assert.Equal(["Desactivar", "Activar"], vm.Centers.Select(c => c.ToggleLabel));
            vm.EditCommand.Execute(vm.Centers[0]);
            Assert.Equal("Editar ADM", vm.FormTitle);

            vm.Search = "adm";
            vm.IncludeInactive = true;
            await HeadlessUi.WaitUntilAsync(() => !vm.IsBusy && urls.Count >= 2);
            Assert.DoesNotContain("isActive", urls[^1], StringComparison.Ordinal);
            await vm.ClearSearchCommand.ExecuteAsync(null);
            Assert.Null(vm.Search);
            window.Close();
        });
    }

    private static readonly FixedAssetItem Laptop = new(Guid.NewGuid(), "EQ-01", "Laptop contabilidad", false,
        new DateOnly(2026, 1, 15), 1200m, 0m, 36, 1200m, 33.33m, "1.2.01", "1.2.91", "5.2.10", "4.9.01", "5.9.01", null, 300m, false);

    [Fact]
    public async Task Activos_fijos_muestran_valor_en_libros_y_el_formulario_de_baja()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var sold = Laptop with { Id = Guid.NewGuid(), Code = "VH-01", Description = "Camioneta", IsDisposed = true };
            var land = Laptop with { Id = Guid.NewGuid(), Code = "TER-01", Description = "Terreno", IsLand = true, UsefulLifeMonths = 0 };
            var preview = new AssetDepreciationPreviewItem(Laptop.Id, "EQ-01", "Laptop contabilidad", new DateOnly(2026, 12, 1), 300m, 900m, 33.33m);
            var posted = new AssetDepreciationItem(Guid.NewGuid(), Laptop.Id, "EQ-01", "Laptop contabilidad", new DateOnly(2026, 12, 1), 33.33m,
                Guid.NewGuid(), DateTimeOffset.UtcNow, true, Guid.NewGuid());
            var api = Api(request => request.RequestUri!.AbsolutePath switch
            {
                var path when path.EndsWith("/cost-centers", StringComparison.Ordinal) => Json(new PagedResult<CostCenterItem>(Centers[..1], 1, 1, 100)),
                var path when path.EndsWith("/preview", StringComparison.Ordinal) => Json(new[] { preview }),
                var path when path.EndsWith("/depreciation", StringComparison.Ordinal) => Json(new[] { posted }),
                var path when path.EndsWith("/reconciliation", StringComparison.Ordinal) => Json(new[]
                {
                    new FixedAssetReconciliationItem("1.2.01", "Equipos", 1200m, 1200m, 0m),
                    new FixedAssetReconciliationItem("1.2.91", "Depreciación acumulada", -300m, -266.67m, -33.33m),
                }),
                _ => Json(new[] { Laptop, sold, land }),
            });
            var vm = new FixedAssetsViewModel(new FixedAssetsApi(api), Session("accounting.fixed-assets.write", "accounting.fixed-assets.post",
                "accounting.fixed-assets.reconcile"), new BudgetApi(api));
            await HeadlessUi.WaitUntilAsync(() => vm.Assets.Count == 3 && vm.HasCostCenters && !vm.IsBusy);
            await vm.ReconcileCommand.ExecuteAsync(null);
            vm.SelectAssetCommand.Execute(Laptop);
            var window = await ShowAsync(new FixedAssetsView { DataContext = vm }, () => vm.HasReconciliation);

            Assert.Equal(900m, Laptop.BookValue);
            Assert.Equal(["En uso", "Dado de baja", "Terreno"], vm.Assets.Select(a => a.StatusLabel));
            Assert.Equal("No se deprecia", land.LifeLabel);
            Assert.Equal("Reversada", vm.PostedRows[0].StatusLabel);
            Assert.Equal([true, false], vm.Reconciliation.Select(r => r.IsReconciled));
            Assert.True(vm.IsDisposing);
            Assert.True(vm.HasPreview);
            Assert.EndsWith($" de {vm.Year}", vm.PeriodLabel, StringComparison.Ordinal);
            vm.Month = 0;
            Assert.Equal(string.Empty, vm.PeriodLabel);

            vm.SelectedCostCenter = vm.CostCenters[1];
            Assert.Equal(Centers[0].Id.ToString(), vm.CostCenterId);
            vm.SelectedCostCenter = vm.CostCenters[0];
            Assert.Equal(string.Empty, vm.CostCenterId);

            vm.Proceeds = "no";
            await vm.DisposeCommand.ExecuteAsync(null);
            Assert.Equal("Indique la fecha de la baja y el valor recibido, con punto decimal.", vm.ErrorMessage);
            vm.CancelDisposalCommand.Execute(null);
            Assert.False(vm.IsDisposing);
            window.Close();
        });
    }

    [Fact]
    public async Task Activos_fijos_sin_permiso_de_centros_se_registran_sin_centro()
    {
        var api = Api(request => request.RequestUri!.AbsolutePath.EndsWith("/cost-centers", StringComparison.Ordinal)
            ? OperationsDashboardFrontendTests.Json(HttpStatusCode.Forbidden, "{}")
            : Json(Array.Empty<FixedAssetItem>()));
        var vm = new FixedAssetsViewModel(new FixedAssetsApi(api), Session("accounting.fixed-assets.write"), new BudgetApi(api));
        await vm.LoadCommand.ExecutionTask!;

        Assert.False(vm.HasCostCenters);
        Assert.Single(vm.CostCenters);
    }

    [Fact]
    public async Task Presupuesto_resume_y_evalua_la_ejecucion()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var accounts = new[]
            {
                new BudgetAccountItem(Guid.NewGuid(), "4.1.01", "Ventas", "Income", "Credit"),
                new BudgetAccountItem(Guid.NewGuid(), "5.2.01", "Publicidad", "Expense", "Debit"),
            };
            var totals = new BudgetTotalsItem(5000m, 5600m, 3000m, 3400m);
            BudgetExecutionRow[] lines =
            [
                new(accounts[0].Id, "4.1.01", "Ventas", "Income", 12, null, null, "Sin centro", true, Guid.NewGuid(), 5000m, 5600m, 600m, true),
                new(accounts[1].Id, "5.2.01", "Publicidad", "Expense", 12, Centers[0].Id, "ADM", "Administración", true, Guid.NewGuid(), 3000m, 3400m, 400m, false),
            ];
            var report = new BudgetReportItem(2026, 12, null, null, false, lines, totals, [new BudgetMonthItem(12, totals)],
                new BudgetReconciliationItem(totals, totals, new BudgetTotalsItem(0m, 0m, 0m, 0m), true));
            var api = Api(request => request.RequestUri!.AbsolutePath.EndsWith("/options", StringComparison.Ordinal)
                ? Json(new BudgetOptionsItem(accounts, Centers[..1]))
                : Json(report));
            var vm = new BudgetsViewModel(new BudgetApi(api), Session("accounting.budgets.read", "accounting.budgets.write"));
            var window = await ShowAsync(new BudgetsView { DataContext = vm }, () => vm.HasReport && !vm.IsBusy);

            Assert.True(vm.IsReconciled);
            Assert.Equal("Diciembre de 2026", vm.RangeLabel);
            Assert.Equal([true, false, true], vm.Report!.Totals.Rows.Select(r => r.IsFavorable));
            Assert.Equal(200m, vm.Report.Totals.Rows[2].Variance);
            Assert.Equal("Diciembre", vm.MonthlyTotals[0].MonthName);
            Assert.False(vm.MonthlyTotals[0].IsUnfavorable);
            Assert.Equal(2, vm.LinesPage.Items.Count);

            vm.YearText = "19";
            await vm.LoadCommand.ExecuteAsync(null);
            Assert.NotNull(vm.YearError);
            Assert.Null(vm.AmountError);
            vm.YearText = "2026";
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.Null(vm.YearError);
            Assert.NotNull(vm.AmountError);
            window.Close();
        });
    }
}
