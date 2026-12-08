using System.Net;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class KitsVariantsAndPricingFrontendTests
{
    private static readonly Guid UnitId = Guid.NewGuid();
    private static readonly Guid ComponentAId = Guid.NewGuid();
    private static readonly Guid KitId = Guid.NewGuid();
    private static readonly Guid WarehouseId = Guid.NewGuid();
    private static readonly Guid PriceListId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();

    [Fact]
    public async Task Formulario_de_kit_agrega_componentes_envia_definicion_y_consulta_disponibilidad()
    {
        var compA = new ProductItem(ComponentAId, "CUAD-01", "Cuaderno", "Product", UnitId, "UND", "Unidad", 5m, true, "ZeroRated", null, null, null, null, 3m, true, null);
        var savedKit = new ProductItem(
            KitId, "KIT-ESC", "Kit escolar", "Kit", UnitId, "UND", "Unidad", 9m, true, "ZeroRated", null, null, null, null, null, false, null,
            KitComponents: [new KitComponentItem(ComponentAId, "CUAD-01", "Cuaderno", "UND", true, 2m)]);
        var requests = new List<HttpRequestMessage>();
        string? postBody = null;

        var session = CreateSession(["inventory.products.read", "inventory.products.write"], ["inventory"]);
        var api = new InventoryApi(CreateClient(session, requests, req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post && path == "/api/v1/products")
            {
                postBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return Json(HttpStatusCode.Created, JsonSerializer.Serialize(savedKit));
            }

            if (path == "/api/v1/warehouses")
            {
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
                {
                    new WarehouseItem(WarehouseId, "MAIN", "Principal", true, true),
                }));
            }

            if (path.EndsWith("/kit-availability", StringComparison.Ordinal))
            {
                var avail = new KitAvailability(
                    KitId, "KIT-ESC", "Kit escolar", "UND", 9m, true,
                    new WarehouseItem(WarehouseId, "MAIN", "Principal", true, true),
                    4m, 6m,
                    [new KitComponentAvailabilityItem(ComponentAId, "CUAD-01", "Cuaderno", "UND", true, "None", 2m, 9m, 4m, 3m)]);
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(avail));
            }

            if (path == "/api/v1/units")
            {
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<UnitItem>([new UnitItem(UnitId, "UND", "Unidad", true)], 1, 1, 20)));
            }

            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<ProductItem>([compA, savedKit], 2, 1, 20)));
        }));

        var vm = new ProductsViewModel(api, session);
        await WaitForIdleAsync(vm);

        vm.Sku = "KIT-ESC";
        vm.Name = "Kit escolar";
        vm.FormKind = KindOption.FormKinds.Single(k => k.Value == "Kit");
        vm.FormUnit = vm.Units.Single();
        vm.FormVat = VatOption.All.Single(v => v.Value == "ZeroRated");
        vm.PriceText = "9";

        Assert.True(vm.IsKit);
        Assert.False(vm.IsProduct);
        Assert.False(vm.TracksInventory);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(vm.KitComponentsError);
        Assert.Null(postBody);

        vm.SelectedComponentProduct = Assert.Single(vm.EligibleKitComponents);
        vm.ComponentQuantityText = "2";
        vm.AddKitComponentCommand.Execute(null);
        Assert.Single(vm.FormKitComponents);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(postBody);
        Assert.Contains("\"kind\":\"Kit\"", postBody, StringComparison.Ordinal);
        Assert.Contains("\"tracksInventory\":false", postBody, StringComparison.Ordinal);
        Assert.Contains($"\"componentProductId\":\"{ComponentAId:D}\"", postBody, StringComparison.Ordinal);

        await vm.CheckKitAvailabilityCommand.ExecuteAsync(savedKit);
        Assert.NotNull(vm.InspectedKitAvailability);
        Assert.Equal(4m, vm.InspectedKitAvailability!.MaxAvailable);
    }

    [Fact]
    public async Task Generador_de_variantes_arma_combinaciones_y_envia_personalizaciones()
    {
        var requests = new List<HttpRequestMessage>();
        string? postBody = null;
        var session = CreateSession(["inventory.products.read", "inventory.products.write"], ["inventory"]);
        var api = new InventoryApi(CreateClient(session, requests, req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post && path == "/api/v1/products/variants/generate")
            {
                postBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                var v1 = new ProductItem(Guid.NewGuid(), "CAM-S-AZUL", "Camisa (S / Azul)", "Product", UnitId, "UND", "Unidad", 15m, true, "Standard", null, null, null, null, 8m, true, null);
                var v2 = new ProductItem(Guid.NewGuid(), "CAM-M-AZUL", "Camisa (M / Azul)", "Product", UnitId, "UND", "Unidad", 16m, true, "Standard", null, null, null, null, 8m, true, null);
                return Json(HttpStatusCode.Created, JsonSerializer.Serialize(new GeneratedVariants(Guid.NewGuid(), [v1, v2])));
            }

            if (path == "/api/v1/units")
            {
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<UnitItem>([new UnitItem(UnitId, "UND", "Unidad", true)], 1, 1, 20)));
            }

            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<ProductItem>([], 0, 1, 20)));
        }));

        var vm = new ProductsViewModel(api, session);
        await WaitForIdleAsync(vm);

        vm.OpenVariantGeneratorCommand.Execute(null);
        vm.VariantBaseSku = "CAM";
        vm.VariantBaseName = "Camisa";
        vm.VariantPriceText = "15";
        vm.VariantCostText = "8";
        vm.NewAxisName = "Talla";
        vm.NewAxisValuesText = "S, M";
        vm.AddVariantAxisCommand.Execute(null);
        vm.NewAxisName = "Color";
        vm.NewAxisValuesText = "Azul";
        vm.AddVariantAxisCommand.Execute(null);

        Assert.Equal(2, vm.VariantPreviews.Count);
        vm.VariantPreviews[1].PriceText = "16";

        await vm.GenerateVariantsCommand.ExecuteAsync(null);
        Assert.NotNull(postBody);
        Assert.Contains("CAM-S-AZUL", postBody, StringComparison.Ordinal);
        Assert.Contains("CAM-M-AZUL", postBody, StringComparison.Ordinal);
        Assert.False(vm.IsVariantGeneratorOpen);
    }

    [Fact]
    public async Task Ventas_aplica_precio_sugerido_de_lista_y_bloquea_cambio_sin_permiso()
    {
        var product = new ProductItem(ComponentAId, "CUAD-01", "Cuaderno", "Product", UnitId, "UND", "Unidad", 5m, true, "ZeroRated", null, null, null, null, 3m, true, null);
        var customerWithList = new CustomerItem(CustomerId, "05", "1710034065", "Cliente Mayorista", null, null, null, true, null, PriceListId, "MAYORISTA", "Mayorista");
        var warehouses = new[] { new WarehouseItem(WarehouseId, "MAIN", "Principal", true, true) };

        string? confirmedBody = null;
        HttpMessageHandler BuildHandler(List<HttpRequestMessage> sink) => new StubHandler(req =>
        {
            sink.Add(req);
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/v1/sales/suggested-price")
            {
                var quote = new SuggestedSalePrice(CustomerId, ComponentAId, 10m, new DateOnly(2026, 12, 6), 4.20m, 5m, PriceListId, "MAYORISTA", "Mayorista", 10m, false);
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(quote));
            }

            if (req.Method == HttpMethod.Post && path == "/api/v1/sales/confirm")
            {
                confirmedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                var sale = new SaleResponse(Guid.NewGuid(), "V-100", customerWithList.Name, CustomerId, new DateOnly(2026, 12, 6),
                    "Confirmed", 38m, 0m, 38m, "NotRequested", Guid.NewGuid(), Guid.NewGuid(), null, null, null, null, []);
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(sale));
            }

            return path switch
            {
                "/api/v1/products" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<ProductItem>([product], 1, 1, 20))),
                "/api/v1/customers" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<CustomerItem>([customerWithList], 1, 1, 20))),
                "/api/v1/warehouses" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(warehouses)),
                _ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<SaleResponse>([], 0, 1, 20))),
            };
        });

        // 1. Sin permiso sales.prices.override: aplica precio sugerido pero rechaza modificarlo
        var restrictedRequests = new List<HttpRequestMessage>();
        var restrictedSession = CreateSession(["sales.invoices.issue"], ["sales", "inventory"]);
        var restrictedClient = new ErpApiClient(new HttpClient(BuildHandler(restrictedRequests)) { BaseAddress = new Uri("https://api.test/") });
        var restrictedVm = new SalesViewModel(new SalesApi(restrictedClient), new InventoryApi(restrictedClient), restrictedSession);
        await WaitForIdleAsync(restrictedVm);

        Assert.False(restrictedVm.CanOverridePrice);
        restrictedVm.SelectedCustomer = customerWithList;
        restrictedVm.QuantityText = "10";
        restrictedVm.SelectedProduct = product;
        await WaitForIdleAsync(restrictedVm);

        Assert.Equal(4.20m, restrictedVm.SuggestedUnitPrice);
        restrictedVm.UnitPriceText = "3.80";
        restrictedVm.AddLineCommand.Execute(null);
        Assert.Equal("No tiene permiso para modificar el precio sugerido.", restrictedVm.ErrorMessage);
        Assert.Empty(restrictedVm.DraftLines);

        // 2. Con permiso sales.prices.override: permite enviar el precio autorizado
        var authorizedRequests = new List<HttpRequestMessage>();
        var authorizedSession = CreateSession(["sales.invoices.issue", "sales.prices.override"], ["sales", "inventory"]);
        var authorizedClient = new ErpApiClient(new HttpClient(BuildHandler(authorizedRequests)) { BaseAddress = new Uri("https://api.test/") });
        var authorizedVm = new SalesViewModel(new SalesApi(authorizedClient), new InventoryApi(authorizedClient), authorizedSession);
        await WaitForIdleAsync(authorizedVm);

        Assert.True(authorizedVm.CanOverridePrice);
        authorizedVm.SelectedCustomer = customerWithList;
        authorizedVm.QuantityText = "10";
        authorizedVm.SelectedProduct = product;
        await WaitForIdleAsync(authorizedVm);

        authorizedVm.UnitPriceText = "3.80";
        authorizedVm.AddLineCommand.Execute(null);
        Assert.Single(authorizedVm.DraftLines);
        Assert.Equal(38.00m, authorizedVm.DraftTotal);

        await authorizedVm.ConfirmCommand.ExecuteAsync(null);
        Assert.NotNull(confirmedBody);
        Assert.Contains("\"unitPrice\":3.8", confirmedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cotizacion_tardia_no_sobrescribe_el_precio_de_la_cantidad_vigente()
    {
        var product = new ProductItem(ComponentAId, "CUAD-01", "Cuaderno", "Product", UnitId, "UND", "Unidad",
            5m, true, "ZeroRated", null, null, null, null, 3m, true, null);
        var customer = new CustomerItem(CustomerId, "05", "1710034065", "Cliente", null, null, null,
            true, null, PriceListId, "MAYORISTA", "Mayorista");
        var releaseOldQuote = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new AsyncStubHandler(async request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/v1/sales/suggested-price")
            {
                var oldQuantity = uri.Query.EndsWith("quantity=1", StringComparison.Ordinal);
                if (oldQuantity)
                    await releaseOldQuote.Task;
                var quote = new SuggestedSalePrice(CustomerId, ComponentAId, oldQuantity ? 1m : 10m,
                    new DateOnly(2026, 12, 7), oldQuantity ? 5m : 4.20m, 5m,
                    PriceListId, "MAYORISTA", "Mayorista", oldQuantity ? 1m : 10m, false);
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(quote));
            }

            return uri.AbsolutePath switch
            {
                "/api/v1/products" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<ProductItem>([product], 1, 1, 20))),
                "/api/v1/customers" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PagedResult<CustomerItem>([customer], 1, 1, 20))),
                "/api/v1/warehouses" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new[] { new WarehouseItem(WarehouseId, "MAIN", "Principal", true, true) })),
                _ => Json(HttpStatusCode.OK, """{"items":[],"totalCount":0,"page":1,"pageSize":20}"""),
            };
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") };
        var api = new ErpApiClient(http);
        var vm = new SalesViewModel(new SalesApi(api), new InventoryApi(api),
            CreateSession(["sales.invoices.issue"], ["sales", "inventory"]));
        await WaitForIdleAsync(vm);

        vm.SelectedCustomer = customer;
        vm.SelectedProduct = product;
        var oldQuote = vm.ConsultSuggestedPriceCommand.ExecuteAsync(null);
        vm.QuantityText = "10";
        await WaitForIdleAsync(vm);
        releaseOldQuote.SetResult();
        await oldQuote;

        Assert.Equal(4.20m, vm.SuggestedUnitPrice);
    }

    private static SessionState CreateSession(IReadOnlyList<string> permissions, IReadOnlyList<string> features)
    {
        var session = new SessionState();
        session.SignIn("test@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Empresa Demo");
        session.SetTenantDetails(permissions, features);
        return session;
    }

    private static ErpApiClient CreateClient(
        SessionState session,
        List<HttpRequestMessage> requests,
        Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(req =>
            {
                requests.Add(req);
                return responder(req);
            }),
        };
        return new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task WaitForIdleAsync(ViewModelBase vm)
    {
        for (var i = 0; i < 100 && vm.IsBusy; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request);
    }
}
