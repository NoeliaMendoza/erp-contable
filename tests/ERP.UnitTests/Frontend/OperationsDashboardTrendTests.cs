using System.Globalization;
using System.Net;
using System.Text;
using System.Web;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Modules.Platform.Views;
using ERP.Frontend.Modules.Sales.ViewModels;
using static ERP.UnitTests.Frontend.OperationsDashboardFrontendTests;

namespace ERP.UnitTests.Frontend;

public sealed class OperationsDashboardTrendTests
{
    /// <summary>Simula el reporte de ventas: ventas en los días indicados del rango y un total fijo para el período anterior.</summary>
    private sealed class SalesReportStub(decimal previousTotal, params (int DayOffset, string Customer, decimal Total)[] sales)
    {
        public int Requests { get; private set; }

        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/sales/report")
            {
                return RespondHealthy(request);
            }

            Requests++;
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            var from = DateOnly.ParseExact(query["from"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var to = DateOnly.ParseExact(query["to"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var pageSize = int.Parse(query["pageSize"]!, CultureInfo.InvariantCulture);
            var isCurrent = pageSize > 1;
            var rows = isCurrent
                ? sales.Where(s => from.AddDays(s.DayOffset) <= to).Select((s, i) => (Date: from.AddDays(s.DayOffset), s.Customer, s.Total, Index: i)).ToList()
                : [];
            var total = isCurrent ? rows.Sum(r => r.Total) : previousTotal;
            var count = isCurrent ? rows.Count : previousTotal > 0 ? 3 : 0;
            var items = string.Join(",", rows.OrderByDescending(r => r.Date).Take(pageSize).Select(r =>
                "{\"id\":\"" + Guid.NewGuid() + "\",\"number\":\"V-" + r.Index.ToString("000", CultureInfo.InvariantCulture)
                + "\",\"customerName\":\"" + r.Customer + "\",\"saleDate\":\"" + r.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                + "\",\"status\":\"Confirmed\",\"subtotal\":" + Inv(r.Total / 1.15m) + ",\"taxTotal\":" + Inv(r.Total - (r.Total / 1.15m))
                + ",\"total\":" + Inv(r.Total) + "}"));
            var body = $$$"""
                {"from":"{{{from:yyyy-MM-dd}}}","to":"{{{to:yyyy-MM-dd}}}",
                 "summary":{"count":{{{count}}},"subtotal":{{{Inv(total / 1.15m)}}},"taxTotal":{{{Inv(total - (total / 1.15m))}}},"total":{{{Inv(total)}}}},
                 "items":{"items":[{{{items}}}],"totalCount":{{{rows.Count}}},"page":1,"pageSize":{{{pageSize}}}}}
                """;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        private static string Inv(decimal value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Canal en tiempo real simulado que expone las devoluciones de llamada del visor.</summary>
    internal sealed class FakeRealtime : IDashboardRealtime
    {
        public Action<string>? Changed { get; private set; }
        public Action<bool>? Connected { get; private set; }
        public int Watches { get; private set; }

        public async Task WatchAsync(Guid tenantId, Action<string> changed, Action<bool> connected, CancellationToken ct)
        {
            Watches++;
            Changed = changed;
            Connected = connected;
            await Task.Delay(Timeout.Infinite, ct);
        }
    }

    [Fact]
    public async Task Inicio_arma_ventas_por_dia_ranking_de_clientes_y_variacion_frente_al_periodo_anterior()
    {
        var stub = new SalesReportStub(100m, (0, "Academia Aurora", 60m), (0, "Estudio Cedro", 40m), (1, "Academia Aurora", 50m));
        var dashboard = CreateShell(stub.Respond).Dashboard;

        await dashboard.ReloadForTestAsync();

        // El panel cuenta los días con la fecha de Ecuador, no con la del equipo que corre la prueba.
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil")).DateTime);
        Assert.Equal(today.Day, dashboard.SalesTrend.Count);
        Assert.True(dashboard.HasSalesTrend);
        Assert.False(dashboard.ShowEmptyTrend);
        Assert.StartsWith("Mejor día: ", dashboard.BestDayLabel, StringComparison.Ordinal);
        Assert.Contains("USD 100,00", dashboard.BestDayLabel, StringComparison.Ordinal);
        Assert.Equal("USD 100,00, 2 ventas", dashboard.SalesTrend[0].ValueLabel);

        Assert.Equal(["Academia Aurora", "Estudio Cedro"], dashboard.TopCustomers.Select(c => c.Name).ToArray());
        var leader = dashboard.TopCustomers[0];
        Assert.Equal(1, leader.Rank);
        Assert.Equal(1d, leader.Share);
        Assert.Equal("USD 110,00", leader.TotalLabel);
        Assert.Equal("73,3 %", leader.PercentLabel);
        Assert.True(dashboard.HasTopCustomers);

        Assert.True(dashboard.HasSalesDelta);
        Assert.True(dashboard.SalesDeltaUp);
        Assert.False(dashboard.SalesDeltaDown);
        Assert.Equal("+50 % vs. mes anterior", dashboard.SalesDeltaLabel);
        Assert.Equal("Comparado con el mismo tramo del mes anterior", dashboard.SalesDeltaTip);
        Assert.Equal("3", dashboard.SalesCountValue);
        Assert.Equal("Ticket promedio USD 50,00", dashboard.AverageTicket);
        Assert.Equal("Mostrando 3 operaciones confirmadas en el período", dashboard.RecentSalesCaption);
        Assert.Contains("Este mes, del ", dashboard.PeriodContextLabel, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "el mes anterior", "mes anterior")]
    [InlineData(2, "los 30 días previos", "30 días previos")]
    public async Task Cambiar_de_periodo_recalcula_el_tramo_de_comparacion(int period, string comparison, string shortName)
    {
        var stub = new SalesReportStub(300m, (0, "Academia Aurora", 150m));
        var dashboard = CreateShell(stub.Respond).Dashboard;
        await dashboard.ReloadForTestAsync();

        dashboard.SelectedPeriod = dashboard.Periods[period];
        Assert.Empty(dashboard.SalesTrend);
        Assert.False(dashboard.HasSalesDelta);
        Assert.Equal(string.Empty, dashboard.SalesDeltaLabel);
        Assert.Equal("Sin ventas para promediar", dashboard.AverageTicket);
        Assert.Equal("—", dashboard.SalesCountValue);
        await dashboard.ReloadForTestAsync();

        Assert.Equal(comparison, dashboard.ComparisonName);
        Assert.True(dashboard.SalesDeltaDown);
        Assert.Equal($"-50 % vs. {shortName}", dashboard.SalesDeltaLabel);
        Assert.Equal($"Comparado con {comparison}", dashboard.SalesDeltaTip);
        Assert.Equal(dashboard.Periods[period].Name, dashboard.Periods[period].ToString());
    }

    [Fact]
    public async Task Sin_ventas_en_ningun_periodo_muestra_estados_vacios()
    {
        var dashboard = CreateShell(new SalesReportStub(0m).Respond).Dashboard;
        await dashboard.ReloadForTestAsync();

        Assert.True(dashboard.ShowEmptyTrend);
        Assert.False(dashboard.HasSalesTrend);
        Assert.Equal(string.Empty, dashboard.BestDayLabel);
        Assert.False(dashboard.HasTopCustomers);
        Assert.Equal("Sin variación", dashboard.SalesDeltaLabel);
        Assert.True(dashboard.ShowEmptySales);
        Assert.Equal("Sin documentos confirmados", dashboard.SalesCount);
        Assert.Equal("No hay documentos confirmados en el rango consultado", dashboard.RecentSalesCaption);
    }

    [Fact]
    public async Task Ventas_nuevas_sin_historial_previo_lo_indica_en_la_variacion()
    {
        var dashboard = CreateShell(new SalesReportStub(0m, (0, "Estudio Cedro", 80m)).Respond).Dashboard;
        await dashboard.ReloadForTestAsync();

        Assert.Equal("Sin ventas para comparar", dashboard.SalesDeltaLabel);
        Assert.Equal("1 venta confirmada", dashboard.SalesCount);
        Assert.Equal("Mostrando 1 operación confirmada en el período", dashboard.RecentSalesCaption);
    }

    [Fact]
    public async Task Pendientes_al_dia_muestran_resumen_sin_atencion()
    {
        var dashboard = CreateShell(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v1/purchase-payables/documents" or "/api/v1/sales/overdue" =>
                Json(HttpStatusCode.OK, """{ "items": [], "totalCount": 0, "page": 1, "pageSize": 50 }"""),
            "/api/v1/stock" => Json(HttpStatusCode.OK, $$"""
                { "warehouse": { "id": "{{Guid.NewGuid()}}", "code": "MATRIZ", "name": "Bodega Principal", "isDefault": true, "isActive": true },
                  "items": { "items": [], "totalCount": 0, "page": 1, "pageSize": 1 } }
                """),
            _ => RespondHealthy(request),
        }).Dashboard;

        await dashboard.ReloadForTestAsync();

        Assert.True(dashboard.AllPendingClear);
        Assert.False(dashboard.HasAttentionPending);
        Assert.Equal(0, dashboard.PendingAttentionCount);
        Assert.Equal("Todo al día", dashboard.PendingSummaryLabel);
        var stock = dashboard.PendingItems.Single(item => item.Name == "Existencias bajo mínimo");
        Assert.Equal("Stock cubierto en Bodega Principal", stock.Context);
        Assert.Equal("Al día", stock.Status);
        Assert.Equal("0", stock.CountDisplay);
        Assert.Contains("Al día", stock.AccessibilityLabel, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    [InlineData((HttpStatusCode)0, "No se pudo conectar con el servidor")]
    [InlineData((HttpStatusCode)1, "La API tardó demasiado en responder.")]
    public async Task Errores_de_la_api_se_muestran_y_reintentar_los_limpia(HttpStatusCode status, string? expected)
    {
        var dashboard = CreateShell(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/v1/sales/report")
            {
                return RespondHealthy(request);
            }

            return status switch
            {
                (HttpStatusCode)0 => throw new HttpRequestException("caída"),
                (HttpStatusCode)1 => throw new TaskCanceledException("tiempo"),
                _ => Json(status, """{ "title": "Fallo del reporte", "status": 500 }"""),
            };
        }).Dashboard;

        await dashboard.ReloadForTestAsync();

        Assert.NotNull(dashboard.ErrorMessage);
        if (expected is not null)
        {
            Assert.Contains(expected, dashboard.ErrorMessage, StringComparison.Ordinal);
        }

        dashboard.RetryCommand.Execute(null);
        Assert.Null(dashboard.ErrorMessage);
        Assert.True(dashboard.IsLoadingSales);
    }

    [Fact]
    public async Task Tiempo_real_actualiza_conexion_y_recarga_las_areas_que_cambian()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var realtime = new FakeRealtime();
            var stub = new SalesReportStub(100m, (0, "Academia Aurora", 120m));
            var shell = CreateShell(stub.Respond, realtime);
            var dashboard = shell.Dashboard;

            dashboard.Activate();
            Assert.Equal("Conectando…", dashboard.ConnectionLabel);
            Assert.False(dashboard.IsOffline);
            await HeadlessUi.WaitUntilAsync(() => realtime.Connected is not null && dashboard.Sales is not null);
            dashboard.Activate();
            Assert.Equal(1, realtime.Watches);

            realtime.Connected!(true);
            await HeadlessUi.WaitUntilAsync(() => dashboard.IsConnected);
            Assert.Equal(string.Empty, dashboard.ConnectionLabel);

            var before = stub.Requests;
            foreach (var area in new[] { "sales", "inventory", "purchases", "platform", "desconocida" })
            {
                realtime.Changed!(area);
            }

            await HeadlessUi.WaitUntilAsync(() => stub.Requests > before);

            dashboard.SelectedPeriod = dashboard.Periods[1];
            Assert.True(dashboard.IsLoadingSales);
            await HeadlessUi.WaitUntilAsync(() => dashboard.Sales is not null);

            realtime.Connected!(false);
            await HeadlessUi.WaitUntilAsync(() => dashboard.IsOffline);
            Assert.Equal("Reconectando…", dashboard.ConnectionLabel);

            dashboard.Deactivate();
            realtime.Connected!(true);
            await HeadlessUi.SettleAsync();
            Assert.False(dashboard.IsConnected);
            Assert.Equal("Sin conexión", dashboard.ConnectionLabel);
        });
    }

    [Fact]
    public async Task Acciones_del_inicio_navegan_a_ventas_y_a_la_empresa()
    {
        var shell = CreateShell(new SalesReportStub(0m, (0, "Academia Aurora", 10m)).Respond);
        var dashboard = shell.Dashboard;
        await dashboard.ReloadForTestAsync();

        var switched = false;
        var company = false;
        dashboard.ChangeTenant = () => switched = true;
        dashboard.OpenCompanySettings = () => company = true;
        dashboard.SwitchTenantCommand.Execute(null);
        dashboard.OpenCompanyCommand.Execute(null);
        Assert.True(switched);
        Assert.True(company);
        Assert.True(dashboard.HasCompanyDetails);

        dashboard.OpenSalesCommand.Execute(null);
        Assert.IsType<SalesViewModel>(shell.Content);
        shell.ReturnHomeCommand.Execute(null);

        dashboard.PendingItems.Single(item => item.Name == "Facturas vencidas").Open.Execute(null);
        Assert.IsType<SalesViewModel>(shell.Content);
    }

    [Theory]
    [InlineData(1366)]
    [InlineData(1050)]
    [InlineData(900)]
    [InlineData(700)]
    public async Task Vista_del_inicio_se_acomoda_al_ancho_de_la_ventana(int width)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var realtime = new FakeRealtime();
            var shell = CreateShell(new SalesReportStub(50m, (0, "Academia Aurora", 70m), (1, "Estudio Cedro", 30m)).Respond, realtime);
            var view = new OperationsDashboardView { DataContext = shell.Dashboard };
            var window = HeadlessUi.Show(view, width);
            await HeadlessUi.WaitUntilAsync(() => shell.Dashboard.Sales is not null && shell.Dashboard.TopCustomers.Count > 0);
            HeadlessUi.Render(window);

            Assert.Equal(width < 780, shell.Dashboard.IsCompactLayout);
            view.DataContext = CreateShell(new SalesReportStub(0m).Respond, realtime).Dashboard;
            await HeadlessUi.SettleAsync();
            window.Width = width + 500;
            await HeadlessUi.SettleAsync();
            HeadlessUi.Render(window);
            window.Close();
        });
    }
}
