using System.Net;
using System.Text.Json;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>Lotes y series: saldos por bodega, vencimientos, recorrido por el kardex y acceso al documento de origen.</summary>
public sealed class TraceabilityFrontendTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Guid Principal = Guid.NewGuid();
    private static readonly Guid Secondary = Guid.NewGuid();
    private static readonly Guid LotProduct = Guid.NewGuid();
    private static readonly Guid SerialProduct = Guid.NewGuid();
    private static readonly Guid SaleId = Guid.NewGuid();
    private static readonly Guid PurchaseId = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 13);

    private sealed class Backend
    {
        public bool Fail { get; set; }
        public bool NoTrackedProducts { get; set; }
        public List<string> Requests { get; } = [];

        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var url = request.RequestUri!.PathAndQuery;
            Requests.Add(url);
            if (Fail)
            {
                return OperationsDashboardFrontendTests.Json(HttpStatusCode.ServiceUnavailable,
                    """{ "title": "Servicio no disponible", "status": 503 }""");
            }

            object body = url switch
            {
                _ when url.StartsWith("/api/v1/warehouses", StringComparison.Ordinal) => new[]
                {
                    new WarehouseItem(Principal, "PRINCIPAL", "Bodega principal", true, true),
                    new WarehouseItem(Secondary, "NORTE", "Bodega norte", false, true),
                },
                _ when url.StartsWith("/api/v1/products?", StringComparison.Ordinal) => new PagedResult<ProductItem>(
                    NoTrackedProducts ? [Product(Guid.NewGuid(), "Resma", "None")]
                        : [Product(LotProduct, "Avena en hojuelas", "Lot"), Product(SerialProduct, "Laptop 14", "Serial"), Product(Guid.NewGuid(), "Resma", "None")],
                    3, 1, 100),
                _ when url.Contains("/lots", StringComparison.Ordinal) => new ProductLots(LotProduct, "YOG", "Avena en hojuelas", "UND", "Lot",
                    new WarehouseItem(Principal, "PRINCIPAL", "Bodega principal", true, true), Today, 1.2m,
                    url.Contains(Secondary.ToString("D"), StringComparison.Ordinal) ? [] :
                    [
                        new StockLotItem(Guid.NewGuid(), Principal, LotProduct, "L-2", Today.AddDays(-2), 3m, true, 1m, 1.2m, 3.6m),
                        new StockLotItem(Guid.NewGuid(), Principal, LotProduct, "L-10", Today.AddDays(10), 5m, false, 1.1m, 1.2m, 6m),
                        new StockLotItem(Guid.NewGuid(), Principal, LotProduct, "L-90", Today.AddDays(90), 7m, false, 1.3m, 1.2m, 8.4m),
                    ]),
                _ when url.Contains("/serials", StringComparison.Ordinal) => new ProductSerials(SerialProduct, "LAP", "Laptop 14", "UND", "Serial", null,
                [
                    new ProductSerialItem(Guid.NewGuid(), SerialProduct, Principal, "PRINCIPAL", "Bodega principal", "SN-B", "Sold", 500m, 500m),
                    new ProductSerialItem(Guid.NewGuid(), SerialProduct, Principal, "PRINCIPAL", "Bodega principal", "SN-A", "Available", 500m, 500m),
                ]),
                _ when url.Contains("/kardex", StringComparison.Ordinal) => Kardex(),
                _ when url.StartsWith("/api/v1/purchases/", StringComparison.Ordinal) =>
                    new TracePurchaseSummary(PurchaseId, "C-0001", "Lácteos del Valle", Today.AddDays(-20), "Confirmed", 120m),
                _ => throw new InvalidOperationException("Ruta no prevista: " + url),
            };
            return OperationsDashboardFrontendTests.Json(HttpStatusCode.OK, JsonSerializer.Serialize(body, body.GetType(), Web));
        }

        private static Kardex Kardex()
        {
            KardexEntry Entry(long seq, string module, string type, Guid doc, decimal qtyIn, decimal qtyOut,
                IReadOnlyList<KardexLot>? lots = null, IReadOnlyList<KardexSerial>? serials = null) =>
                new(Guid.NewGuid(), seq, Today.AddDays((int)seq - 10), DateTimeOffset.UtcNow, qtyIn > 0 ? "In" : "Out", module, type, doc,
                    qtyIn, qtyOut, 1m, 1m, null, null, lots, serials);
            return new(LotProduct, "YOG", "Avena en hojuelas", "UND", new WarehouseItem(Principal, "PRINCIPAL", "Bodega principal", true, true),
                15m, 1.2m, new PagedResult<KardexEntry>(
                [
                    Entry(3, "sales", "invoice", SaleId, 0m, 2m, [new KardexLot("L-10", Today.AddDays(10), 2m, 1.1m)]),
                    Entry(1, "purchases", "receipt", PurchaseId, 7m, 0m,
                        [new KardexLot("L-10", Today.AddDays(10), 7m, 1.1m), new KardexLot("L-90", Today.AddDays(90), 7m, 1.3m)]),
                    Entry(2, "inventory", "adjustment", Guid.NewGuid(), 0m, 1m, [new KardexLot("L-90", Today.AddDays(90), 1m, 1.3m)]),
                    Entry(4, "sales", "sale", SaleId, 0m, 1m, serials: [new KardexSerial("SN-B", 500m)]),
                ], 4, 1, 100));
        }
    }

    private static ProductItem Product(Guid id, string name, string mode) =>
        new(id, name.ToUpperInvariant(), name, "Product", Guid.NewGuid(), "UND", "Unidad", 2m, true, "Rate15", null, null, null, null, 1m, true, null, mode);

    private static (TraceabilityViewModel Model, Backend Backend) Create(params string[] permissions)
    {
        var backend = new Backend();
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(OperationsDashboardFrontendTests.TenantId, "Comercial Andina Demo S.A.");
        session.SetTenantDetails(["inventory.kardex.read", .. permissions], ["inventory"]);
        var api = new ErpApiClient(new HttpClient(new OperationsDashboardFrontendTests.StubHandler(backend.Respond))
        {
            BaseAddress = new Uri("https://api.test/"),
        });
        return (new TraceabilityViewModel(new InventoryApi(api), session, api), backend);
    }

    [Fact]
    public async Task Muestra_solo_articulos_con_lote_o_serie_y_marca_vencidos_y_por_vencer()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (vm, _) = Create();
            var window = HeadlessUi.Show(new TraceabilityView { DataContext = vm });
            await HeadlessUi.WaitUntilAsync(() => vm.Lots.Count == 3 && !vm.IsBusy);
            HeadlessUi.Render(window);

            Assert.Equal(["Avena en hojuelas", "Laptop 14"], vm.Products.Select(p => p.Name));
            Assert.Equal("Bodega principal", vm.SelectedWarehouse!.Name);
            Assert.Equal(["Vencido", "Por vencer", "Vigente"], vm.Lots.Select(l => l.StatusLabel));
            Assert.Equal("3 lote(s), 1 por vencer, 1 vencido(s), valor USD 18,00", vm.LotsSummary);
            Assert.Equal(["1,0000", "1,1000", "1,3000"], vm.Lots.Select(l => l.CostLabel));
            Assert.Equal("11/12/2026", vm.Lots[0].ExpirationLabel);
            Assert.True(vm.IsLotProduct);
            window.Close();
        });
    }

    [Fact]
    public async Task Cambiar_bodega_vuelve_a_consultar_y_muestra_estado_vacio()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SelectedWarehouse = vm.Warehouses.Single(w => w.Code == "NORTE");
        await vm.LoadBalancesCommand.ExecuteAsync(null);

        Assert.Empty(vm.Lots);
        Assert.True(vm.ShowLotsEmpty);
        Assert.Contains(backend.Requests, r => r.Contains("/lots", StringComparison.Ordinal) && r.Contains(Secondary.ToString("D"), StringComparison.Ordinal));
        Assert.Contains(backend.Requests, r => r.Contains("onlyAvailable=true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task El_recorrido_del_lote_filtra_el_kardex_y_abre_la_venta_o_la_compra_de_origen()
    {
        var (vm, _) = Create("sales.invoices.read", "purchases.documents.read");
        Guid? opened = null;
        vm.OpenSale = id => opened = id;
        await vm.LoadCommand.ExecuteAsync(null);

        await vm.TraceLotCommand.ExecuteAsync(vm.Lots.Single(l => l.LotCode == "L-10"));

        Assert.Equal("Recorrido del lote L-10", vm.TraceTitle);
        Assert.Equal(["Compra", "Venta"], vm.Movements.Select(m => m.SourceLabel));
        Assert.Equal(["7", ""], vm.Movements.Select(m => m.InLabel));
        Assert.Equal(["", "2"], vm.Movements.Select(m => m.OutLabel));

        await vm.OpenSourceCommand.ExecuteAsync(vm.Movements[1]);
        Assert.Equal(SaleId, opened);

        await vm.OpenSourceCommand.ExecuteAsync(vm.Movements[0]);
        Assert.Equal("Compra C-0001, proveedor Lácteos del Valle, fecha 23/11/2026, total USD 120,00", vm.SourceDetail);

        vm.CloseTraceCommand.Execute(null);
        Assert.False(vm.HasTrace);
        Assert.Empty(vm.Movements);
    }

    [Fact]
    public async Task Sin_permiso_de_ventas_no_abre_la_venta_y_lo_explica()
    {
        var (vm, _) = Create();
        var opened = false;
        vm.OpenSale = _ => opened = true;
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.TraceLotCommand.ExecuteAsync(vm.Lots.Single(l => l.LotCode == "L-10"));

        await vm.OpenSourceCommand.ExecuteAsync(vm.Movements.Single(m => m.IsSale));

        Assert.False(opened);
        Assert.Contains("No tiene permiso para abrir ventas", vm.SourceDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Articulo_por_serie_lista_series_y_su_recorrido()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);

        vm.SelectedProduct = vm.Products.Single(p => p.TrackingMode == "Serial");
        await vm.LoadBalancesCommand.ExecuteAsync(null);

        Assert.True(vm.IsSerialProduct);
        Assert.Empty(vm.Lots);
        Assert.Equal(["SN-A", "SN-B"], vm.Serials.Select(s => s.SerialNumber));
        Assert.Equal(["Disponible", "Vendida"], vm.Serials.Select(s => s.StatusLabel));
        Assert.Contains(backend.Requests, r => r.Contains("/serials", StringComparison.Ordinal) && r.Contains("status=Available", StringComparison.Ordinal));

        await vm.TraceSerialCommand.ExecuteAsync(vm.Serials.Single(s => s.SerialNumber == "SN-B"));
        Assert.Equal("Venta", Assert.Single(vm.Movements).SourceLabel);
    }

    [Fact]
    public async Task Sin_articulos_con_trazabilidad_muestra_estado_vacio()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);
        backend.NoTrackedProducts = true;
        backend.Requests.Clear();
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Null(vm.SelectedProduct);
        Assert.Empty(vm.Lots);

        Assert.False(vm.HasProducts);
        Assert.True(vm.ShowNoProducts);
        Assert.DoesNotContain(backend.Requests, r => r.Contains("/lots", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Un_error_de_la_api_se_muestra_y_se_puede_reintentar()
    {
        var (vm, backend) = Create();
        backend.Fail = true;
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.NotNull(vm.ErrorMessage);
        Assert.False(vm.ShowNoProducts);

        backend.Fail = false;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(3, vm.Lots.Count);
    }
}
