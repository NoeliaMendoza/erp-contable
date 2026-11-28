using System.Net;
using System.Text;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Reporting.ViewModels;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.UnitTests.Frontend;

public sealed class ReportingFrontendTests
{
    private static readonly Guid ProductId = Guid.Parse("0195a000-0000-7000-8000-00000000c101");
    private static readonly Guid WarehouseId = Guid.Parse("0195a000-0000-7000-8000-00000000c102");
    private static readonly Guid SaleId = Guid.Parse("0195a000-0000-7000-8000-00000000c103");

    [Fact]
    public async Task SalesApi_serializa_el_rango_en_formato_iso()
    {
        var requests = new List<string>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            return Json(HttpStatusCode.OK, EmptyReportJson);
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        await api.GetReportAsync(new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), 2, 20,
            TestContext.Current.CancellationToken);

        Assert.Equal("/api/v1/sales/report?from=2026-01-02&to=2026-01-31&page=2&pageSize=20", Assert.Single(requests));
    }

    [Fact]
    public async Task Dashboard_carga_consultas_del_servidor_y_pagina_ventas()
    {
        var requests = new List<string>();
        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.PathAndQuery;
            lock (requests)
            {
                requests.Add(path);
            }

            return path.StartsWith("/api/v1/sales/report?", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, SalesReportJson)
                : path.StartsWith("/api/v1/stock?", StringComparison.Ordinal)
                    ? Json(HttpStatusCode.OK, StockReportJson)
                    : Json(HttpStatusCode.NotFound, "{\"detail\":\"Ruta no esperada.\"}");
        });
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api));

        await WaitForIdleAsync(vm);

        Assert.Equal("USD 11,20", vm.SalesTodayLabel);
        Assert.Equal("1 artículo", vm.LowStockLabel);
        Assert.Equal("Confirmada", vm.SalesRows[0].StatusLabel);
        Assert.Equal("1 venta", vm.SelectedSalesCountLabel);
        Assert.Single(vm.SalesRows);
        Assert.Single(vm.LowStockItems);
        Assert.Contains(requests, request => request.Contains("/api/v1/stock?", StringComparison.Ordinal)
            && request.Contains("belowMinimum=true", StringComparison.Ordinal));
        Assert.Contains(requests, request => request.Contains("/api/v1/sales/report?", StringComparison.Ordinal)
            && request.Contains("page=1&pageSize=20", StringComparison.Ordinal));

        await vm.NextPageCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Page);
        Assert.Contains(requests, request => request.Contains("/api/v1/sales/report?", StringComparison.Ordinal)
            && request.Contains("page=2&pageSize=20", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dashboard_rechaza_periodo_invertido_y_fecha_incompleta_sin_llamar_a_la_api()
    {
        var requests = new List<string>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            return request.RequestUri!.AbsolutePath.StartsWith("/api/v1/sales/report", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, SalesReportJson)
                : Json(HttpStatusCode.OK, StockReportJson);
        });
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api));
        await WaitForIdleAsync(vm);
        requests.Clear();

        vm.FromDate = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);
        vm.ToDate = new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);
        await vm.ApplyFiltersCommand.ExecuteAsync(null);

        Assert.Equal("La fecha inicial no puede ser posterior a la fecha final.", vm.ErrorMessage);
        Assert.Empty(requests);

        vm.FromDate = null;
        await vm.ApplyFiltersCommand.ExecuteAsync(null);

        Assert.Equal("Seleccione las fechas de inicio y fin del reporte.", vm.ErrorMessage);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Dashboard_muestra_el_error_de_la_api_y_limpia_los_datos()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.ServiceUnavailable,
            "{\"detail\":\"Servicio de reportes no disponible.\"}"));
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api));

        await WaitForIdleAsync(vm);

        Assert.Equal("Servicio de reportes no disponible.", vm.ErrorMessage);
        Assert.Empty(vm.SalesRows);
        Assert.Empty(vm.LowStockItems);
        Assert.Equal("—", vm.SalesTodayLabel);
    }

    [Fact]
    public async Task Dashboard_restablece_el_periodo_y_recarga_al_limpiar_filtros()
    {
        var requests = new List<string>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            return request.RequestUri!.AbsolutePath.StartsWith("/api/v1/sales/report", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, SalesReportJson)
                : Json(HttpStatusCode.OK, StockReportJson);
        });
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api));
        await WaitForIdleAsync(vm);
        vm.FromDate = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        vm.ToDate = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        requests.Clear();

        await vm.ClearFiltersCommand.ExecuteAsync(null);

        Assert.Equal(DateTime.Today.AddDays(-30), vm.FromDate!.Value.Date);
        Assert.Equal(DateTime.Today, vm.ToDate!.Value.Date);
        Assert.NotEmpty(requests);
        Assert.NotNull(vm.SuccessMessage);
    }

    private static async Task WaitForIdleAsync(ViewModelBase viewModel)
    {
        for (var i = 0; i < 100 && viewModel.IsBusy; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static readonly string EmptyReportJson = """
        {"from":"2026-01-02","to":"2026-01-31","summary":{"count":0,"subtotal":0,"taxTotal":0,"total":0},"items":{"items":[],"totalCount":0,"page":2,"pageSize":20}}
        """;

    private static readonly string SalesReportJson = $$$"""
        {"from":"2026-11-01","to":"2026-11-28","summary":{"count":1,"subtotal":10,"taxTotal":1.2,"total":11.2},"items":{"items":[{"id":"{{{SaleId}}}","number":"V-001","customerName":"Cliente de prueba","saleDate":"2026-11-28","status":"Confirmed","subtotal":10,"taxTotal":1.2,"total":11.2}],"totalCount":41,"page":1,"pageSize":20}}
        """;

    private static readonly string StockReportJson = $$$"""
        {"warehouse":{"id":"{{{WarehouseId}}}","code":"PRINCIPAL","name":"Bodega principal","isDefault":true,"isActive":true},"items":{"items":[{"productId":"{{{ProductId}}}","sku":"CUAD-001","name":"Cuaderno","unitCode":"UND","isActive":true,"quantityOnHand":2,"quantityReserved":0,"available":2,"averageCost":3,"totalValue":6,"minStock":5,"belowMinimum":true}],"totalCount":1,"page":1,"pageSize":100}}
        """;

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
