using System.Globalization;
using System.Net;
using System.Text.Json;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;
using static ERP.UnitTests.Frontend.InventoryFrontendTests;

namespace ERP.UnitTests.Frontend;

/// <summary>Pantalla de existencias y kardex (INV-03) contra una API simulada.</summary>
public sealed class StockFrontendTests
{
    private static readonly Guid Principal = Guid.Parse("0195a000-0000-7000-8000-00000000f001");
    private static readonly Guid Norte = Guid.Parse("0195a000-0000-7000-8000-00000000f002");
    private static readonly Guid Cuaderno = Guid.Parse("0195a000-0000-7000-8000-0000000000c1");

    private static readonly string Warehouses = $$"""
        [{"id":"{{Principal}}","code":"PRINCIPAL","name":"Bodega principal","isDefault":true,"isActive":true},
         {"id":"{{Norte}}","code":"NORTE","name":"Bodega norte","isDefault":false,"isActive":true}]
        """;

    private static string Stock(Guid warehouseId, int totalCount = 1, decimal? queryTotal = null) => $$"""
        {"warehouse":{"id":"{{warehouseId}}","code":"X","name":"Bodega","isDefault":true,"isActive":true},
         "items":{"items":[{"productId":"{{Cuaderno}}","sku":"CUAD-001","name":"Cuaderno","unitCode":"UND","isActive":true,
           "quantityOnHand":6,"quantityReserved":0,"available":6,"averageCost":3,"totalValue":18,"minStock":10,"belowMinimum":true}],
         "totalCount":{{totalCount}},"page":1,"pageSize":20},
         "totalValue":{{queryTotal?.ToString(CultureInfo.InvariantCulture) ?? "null"}} }
        """;

    private static readonly string KardexJson = $$"""
        {"productId":"{{Cuaderno}}","sku":"CUAD-001","name":"Cuaderno","unitCode":"UND",
         "warehouse":{"id":"{{Principal}}","code":"PRINCIPAL","name":"Bodega principal","isDefault":true,"isActive":true},
         "quantityOnHand":6,"averageCost":3,
         "entries":{"items":[
           {"movementId":"{{Guid.Empty}}","sequence":1,"movementDate":"2026-11-20","registeredAtUtc":"2026-11-20T10:00:00Z","kind":"Entrada",
            "sourceModule":"purchases","sourceDocumentType":"receipt","sourceDocumentId":"{{Guid.Empty}}","quantityIn":10,"quantityOut":0,
            "unitCost":3,"lineCost":30,"quantityAfter":10,"averageCostAfter":3},
           {"movementId":"{{Guid.Empty}}","sequence":2,"movementDate":"2026-11-20","registeredAtUtc":"2026-11-20T11:00:00Z","kind":"Salida",
            "sourceModule":"sales","sourceDocumentType":"invoice","sourceDocumentId":"{{Guid.Empty}}","quantityIn":0,"quantityOut":4,
            "unitCost":3,"lineCost":12,"quantityAfter":6,"averageCostAfter":3}],
         "totalCount":2,"page":1,"pageSize":50} }
        """;

    [Fact]
    public async Task Valorizacion_muestra_el_total_de_la_consulta_y_distingue_el_subtotal_de_pagina()
    {
        var (complete, _) = await CreateAsync(totalCount: 21, queryTotal: 175.70m);
        var (partial, _) = await CreateAsync(totalCount: 21);

        Assert.Equal("Valor total de la consulta (USD)", complete.TotalValueCaption);
        Assert.Equal(175.70m.ToString("N2", CultureInfo.CurrentCulture), complete.TotalValueLabel);
        Assert.Equal("Subtotal de esta página (USD)", partial.TotalValueCaption);
        Assert.Equal(18m.ToString("N2", CultureInfo.CurrentCulture), partial.TotalValueLabel);
    }

    [Fact]
    public async Task Abre_en_la_bodega_principal_con_sus_existencias()
    {
        var (vm, requests) = await CreateAsync();

        Assert.Equal(Principal, vm.SelectedWarehouse!.Id);
        Assert.Equal(2, vm.Warehouses.Count);
        Assert.Contains(requests, r => r.Contains("api/v1/stock?", StringComparison.Ordinal) && r.Contains($"warehouseId={Principal}", StringComparison.Ordinal));
        var item = Assert.Single(vm.Items);
        Assert.Equal("6 UND", item.QuantityLabel);
        Assert.Equal("Bajo el mínimo", item.Alert);
        Assert.Contains("18", vm.TotalValueLabel, StringComparison.Ordinal);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public async Task Kardex_muestra_entradas_y_salidas_con_su_saldo()
    {
        var (vm, _) = await CreateAsync();

        await vm.ShowKardexCommand.ExecuteAsync(vm.Items[0]);

        Assert.True(vm.HasKardex);
        Assert.Collection(vm.KardexEntries,
            e => Assert.Equal(("Compra", "10", "", "10", "3.0000"), (e.Source, e.InLabel, e.OutLabel, e.BalanceLabel, e.AverageLabel.Replace(',', '.'))),
            e => Assert.Equal(("Venta", "", "4", "6"), (e.Source, e.InLabel, e.OutLabel, e.BalanceLabel)));

        vm.CloseKardexCommand.Execute(null);

        Assert.False(vm.HasKardex);
        Assert.Empty(vm.KardexEntries);
    }

    [Fact]
    public async Task Cambiar_de_bodega_recarga_y_cierra_el_kardex()
    {
        var (vm, requests) = await CreateAsync();
        await vm.ShowKardexCommand.ExecuteAsync(vm.Items[0]);

        vm.SelectedWarehouse = vm.Warehouses.Single(w => w.Id == Norte);
        await WaitForIdleAsync(vm);

        Assert.False(vm.HasKardex);
        Assert.Contains(requests, r => r.Contains($"warehouseId={Norte}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Paginacion_avanza_retrocede_y_la_busqueda_vuelve_a_la_primera()
    {
        var (vm, requests) = await CreateAsync(totalCount: 45);
        Assert.Equal(3, vm.TotalPages);
        Assert.False(vm.CanGoPrevious);

        await vm.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Page);
        Assert.True(vm.CanGoPrevious);

        await vm.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Page);
        await vm.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Page);

        await vm.NextPageCommand.ExecuteAsync(null);
        vm.Search = "cuad";
        await vm.SearchNowCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Page);
        Assert.Contains(requests, r => r.Contains("search=cuad", StringComparison.Ordinal) && r.Contains("page=1&", StringComparison.Ordinal));

        vm.ClearSearchCommand.Execute(null);
        Assert.Null(vm.Search);
    }

    [Fact]
    public void Etiquetas_de_bodegas_y_kardex()
    {
        Assert.Equal("Principal (principal)", new WarehouseItem(Guid.Empty, "P", "Principal", true, true).Display);
        Assert.Equal("Norte (inactiva)", new WarehouseItem(Guid.Empty, "N", "Norte", false, false).Display);
        Assert.Equal("Norte", new WarehouseItem(Guid.Empty, "N", "Norte", false, true).Display);

        var sinMinimo = new StockItem(Guid.Empty, "S", "Sin mínimo", "UND", true, 1, 0, 1, 1, 1, null, false);
        Assert.Equal("—", sinMinimo.MinimumLabel);
        Assert.Equal(string.Empty, sinMinimo.Alert);

        var antiguo = new KardexEntry(Guid.Empty, 1, default, default, "Salida", "otro", "x", Guid.Empty, 0, 1, null, 0, null, null);
        Assert.Equal(("otro", "—", "—"), (antiguo.Source, antiguo.BalanceLabel, antiguo.AverageLabel));
    }

    [Theory]
    [InlineData(true, 1, 4.25)]
    [InlineData(false, 2, null)]
    public async Task Ajuste_envia_bodega_articulo_y_costo_correctos_y_abre_el_ultimo_kardex(bool increase, int kind, double? cost)
    {
        var journalId = Guid.NewGuid();
        string? payload = null;
        var (vm, requests) = await CreateAsync(canAdjust: true, kardexPages: 2, adjustment: req =>
        {
            payload = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return Json(HttpStatusCode.OK, $$"""{"journalEntryId":"{{journalId}}","totalCost":8.5}""");
        });
        vm.OpenAdjustmentCommand.Execute(Assert.Single(vm.Items));
        vm.AdjustmentIsIncrease = increase;
        vm.AdjustmentQuantity = "2";
        vm.AdjustmentUnitCost = "4,25";
        vm.AdjustmentReason = "  Conteo físico  ";
        vm.AdjustmentAccountCode = "5.01";

        await vm.SaveAdjustmentCommand.ExecuteAsync(null);

        using var json = JsonDocument.Parse(Assert.IsType<string>(payload));
        var body = json.RootElement;
        Assert.Equal(Principal, body.GetProperty("warehouseId").GetGuid());
        Assert.Equal(Cuaderno, body.GetProperty("productId").GetGuid());
        Assert.Equal(kind, body.GetProperty("kind").GetInt32());
        Assert.Equal(2m, body.GetProperty("quantity").GetDecimal());
        Assert.Equal("Conteo físico", body.GetProperty("reason").GetString());
        Assert.Equal(cost, body.GetProperty("unitCost").ValueKind == JsonValueKind.Null ? null : body.GetProperty("unitCost").GetDouble());
        Assert.False(vm.HasAdjustment);
        Assert.Contains(journalId.ToString(), vm.AdjustmentMessage, StringComparison.Ordinal);
        Assert.Equal(2, vm.SelectedKardex!.Entries.Page);
        Assert.Contains(requests, r => r.Contains("/kardex?page=2&", StringComparison.Ordinal));

        await vm.PreviousKardexPageCommand.ExecuteAsync(null);
        Assert.True(vm.CanGoNextKardex);
        await vm.NextKardexPageCommand.ExecuteAsync(null);
        Assert.True(vm.CanGoPreviousKardex);
    }

    [Fact]
    public async Task Ajuste_con_datos_incompletos_o_periodo_rechazado_mantiene_el_formulario_abierto()
    {
        var (vm, requests) = await CreateAsync(canAdjust: true, adjustment: _ =>
            Json(HttpStatusCode.UnprocessableEntity, """{"detail":"El período está cerrado"}"""));
        vm.OpenAdjustmentCommand.Execute(Assert.Single(vm.Items));
        await vm.SaveAdjustmentCommand.ExecuteAsync(null);
        Assert.Contains("motivo", vm.ErrorMessage, StringComparison.Ordinal);
        vm.AdjustmentReason = "Conteo";
        vm.AdjustmentAccountCode = "5.01";
        vm.AdjustmentQuantity = "0,00001";
        await vm.SaveAdjustmentCommand.ExecuteAsync(null);
        Assert.Contains("cantidad", vm.ErrorMessage, StringComparison.Ordinal);
        vm.AdjustmentQuantity = "2";
        await vm.SaveAdjustmentCommand.ExecuteAsync(null);
        Assert.Contains("costo", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/v1/stock/adjustments", requests);
        vm.AdjustmentUnitCost = "3";
        await vm.SaveAdjustmentCommand.ExecuteAsync(null);
        Assert.Equal("El período está cerrado", vm.ErrorMessage);
        Assert.True(vm.HasAdjustment);
        Assert.Null(vm.AdjustmentMessage);
    }

    [Theory]
    [InlineData(true, "8", 2.0, 3.5)]
    [InlineData(false, "4", -2.0, null)]
    public async Task Conteo_fisico_registra_revisa_diferencia_y_aplica_ajuste_vinculado_al_kardex(
        bool surplus, string countedText, double expectedDifference, double? expectedSentCost)
    {
        var countId = Guid.NewGuid();
        var adjustmentId = Guid.NewGuid();
        var movementId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        string? registerPayload = null;
        string? applyPayload = null;
        var applied = false;

        var (vm, requests) = await CreateAsync(
            canAdjust: true,
            kardexPages: 2,
            counts: req =>
            {
                var url = req.RequestUri!.PathAndQuery;
                if (req.Method == HttpMethod.Post && url == "/api/v1/stock/physical-counts")
                {
                    registerPayload = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    return Json(HttpStatusCode.OK, CountJson(countId, 6m, decimal.Parse(countedText), (decimal)expectedDifference, 3m, null, null, null, null, null));
                }

                if (req.Method == HttpMethod.Post && url == $"/api/v1/stock/physical-counts/{countId:D}/apply")
                {
                    applyPayload = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    applied = true;
                    return Json(HttpStatusCode.OK, CountJson(countId, 6m, decimal.Parse(countedText), (decimal)expectedDifference, 3.5m, 7m, "2026-12-02T12:00:00Z", adjustmentId, movementId, journalId));
                }

                var items = registerPayload is null
                    ? "[]"
                    : applied
                        ? $"[{CountJson(countId, 6m, decimal.Parse(countedText), (decimal)expectedDifference, 3.5m, 7m, "2026-12-02T12:00:00Z", adjustmentId, movementId, journalId)}]"
                        : $"[{CountJson(countId, 6m, decimal.Parse(countedText), (decimal)expectedDifference, 3m, null, null, null, null, null)}]";
                return Json(HttpStatusCode.OK, $$"""{"items":{{items}},"totalCount":{{(registerPayload is null ? 0 : 1)}},"page":1,"pageSize":10}""");
            });

        await vm.OpenCountsCommand.ExecuteAsync(Assert.Single(vm.Items));
        Assert.True(vm.HasCounts);
        Assert.True(vm.CanRegisterCount);

        vm.CountQuantity = "-1";
        await vm.RegisterCountCommand.ExecuteAsync(null);
        Assert.Contains("no negativa", vm.ErrorMessage, StringComparison.Ordinal);

        vm.CountQuantity = countedText;
        await vm.RegisterCountCommand.ExecuteAsync(null);
        Assert.NotNull(registerPayload);
        Assert.NotNull(vm.SelectedCount);
        Assert.True(vm.CanApplyCount);
        Assert.True(vm.SelectedCountHasDifference);
        Assert.Equal(surplus, vm.SelectedCountHasSurplus);
        Assert.Equal(!surplus, vm.SelectedCountIsShortage);

        await vm.ApplyCountCommand.ExecuteAsync(null);
        Assert.Contains("contrapartida", vm.ErrorMessage, StringComparison.Ordinal);

        vm.CountAccountCode = " 5.01.02 ";
        if (surplus)
        {
            Assert.Equal("3", vm.CountUnitCost);
            vm.CountUnitCost = "3,50";
        }

        await vm.ApplyCountCommand.ExecuteAsync(null);

        using var applyJson = JsonDocument.Parse(Assert.IsType<string>(applyPayload));
        var body = applyJson.RootElement;
        Assert.Equal("5.01.02", body.GetProperty("offsetAccountCode").GetString());
        Assert.Equal(expectedSentCost, body.GetProperty("unitCost").ValueKind == JsonValueKind.Null ? null : body.GetProperty("unitCost").GetDouble());
        Assert.Contains(adjustmentId.ToString(), vm.AdjustmentMessage, StringComparison.Ordinal);
        Assert.Contains(movementId.ToString(), vm.AdjustmentMessage, StringComparison.Ordinal);
        Assert.Contains(journalId.ToString(), vm.AdjustmentMessage, StringComparison.Ordinal);
        Assert.Equal(2, vm.SelectedKardex!.Entries.Page);
        await vm.ShowCountKardexCommand.ExecuteAsync(vm.SelectedCount);
        Assert.Equal(2, vm.SelectedKardex!.Entries.Page);
        Assert.Equal(2, requests.Count(r => r.Contains($"&movementId={movementId:D}", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Conteo_sin_diferencias_se_confirma_sin_cuenta_y_rol_consulta_no_puede_registrar()
    {
        var countId = Guid.NewGuid();
        var pendingJson = CountJson(countId, 6m, 6m, 0m, 3m, null, null, null, null, null);
        var confirmedJson = CountJson(countId, 6m, 6m, 0m, 3m, 0m, "2026-12-02T12:00:00Z", null, null, null);
        var confirmed = false;

        var (readOnlyVm, _) = await CreateAsync(
            canAdjust: false,
            counts: _ => Json(HttpStatusCode.OK, $$"""{"items":[{{pendingJson}}],"totalCount":1,"page":1,"pageSize":10}"""));
        await readOnlyVm.OpenCountsCommand.ExecuteAsync(Assert.Single(readOnlyVm.Items));
        Assert.True(readOnlyVm.HasCounts);
        Assert.False(readOnlyVm.CanRegisterCount);
        Assert.False(readOnlyVm.CanApplyCount);

        var (vm, requests) = await CreateAsync(
            canAdjust: true,
            counts: req =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.PathAndQuery.EndsWith("/apply", StringComparison.Ordinal))
                {
                    confirmed = true;
                    return Json(HttpStatusCode.OK, confirmedJson);
                }

                var item = confirmed ? confirmedJson : pendingJson;
                return Json(HttpStatusCode.OK, $$"""{"items":[{{item}}],"totalCount":1,"page":1,"pageSize":10}""");
            });

        await vm.OpenCountsCommand.ExecuteAsync(Assert.Single(vm.Items));
        Assert.True(vm.SelectedCountNoDifference);
        Assert.False(vm.SelectedCountHasDifference);

        await vm.ApplyCountCommand.ExecuteAsync(null);
        Assert.True(confirmed);
        Assert.Contains("sin diferencias", vm.AdjustmentMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(requests, r => r.Contains("/kardex", StringComparison.Ordinal));

        var productWithBarcode = new ProductItem(Guid.NewGuid(), "CUAD-01", "Cuaderno", "Product", Guid.NewGuid(), "UND", "Unidad",
            5m, true, "Standard", null, "Papelería", "786123", null, 3m, true, 10m);
        Assert.Contains("786123", productWithBarcode.SubtitleLabel, StringComparison.Ordinal);
        var stockWithBarcode = new StockItem(Guid.NewGuid(), "CUAD-01", "Cuaderno", "UND", true, 6m, 0m, 6m, 3m, 18m, 10m, true, "786123");
        Assert.Equal("Cód. barras: 786123", stockWithBarcode.BarcodeLabel);
    }

    [Fact]
    public async Task Conteo_desactualizado_muestra_error_y_no_recarga_existencias()
    {
        var pending = CountJson(Guid.NewGuid(), 6m, 6m, 0m, 3m, null, null, null, null, null);
        const string error = "Hubo movimientos después del registro.";
        var (vm, requests) = await CreateAsync(
            canAdjust: true,
            counts: req => req.Method == HttpMethod.Post
                ? Json(HttpStatusCode.Conflict, $$"""{"detail":"{{error}}","code":"physical_count_stale"}""")
                : Json(HttpStatusCode.OK, $$"""{"items":[{{pending}}],"totalCount":1,"page":1,"pageSize":10}"""));

        await vm.OpenCountsCommand.ExecuteAsync(Assert.Single(vm.Items));
        var requestsBeforeApply = requests.Count;

        await vm.ApplyCountCommand.ExecuteAsync(null);

        Assert.Equal(error, vm.ErrorMessage);
        Assert.True(vm.CanApplyCount);
        Assert.False(vm.IsBusy);
        Assert.EndsWith("/apply", Assert.Single(requests.Skip(requestsBeforeApply)), StringComparison.Ordinal);
    }

    private static string CountJson(
        Guid id,
        decimal recorded,
        decimal counted,
        decimal difference,
        decimal unitCost,
        decimal? adjustmentCost,
        string? appliedAt,
        Guid? adjustmentId,
        Guid? movementId,
        Guid? journalId) => $$"""
        {"id":"{{id}}","warehouseId":"{{Principal}}","productId":"{{Cuaderno}}","productSku":"CUAD-001","productName":"Cuaderno","unitCode":"UND",
         "recorded":{{recorded.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
         "counted":{{counted.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
         "difference":{{difference.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
         "unitCost":{{unitCost.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
         "adjustmentCost":{{(adjustmentCost is { } ac ? ac.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null")}},
         "createdAt":"2026-12-02T10:00:00Z",
         "appliedAt":{{(appliedAt is null ? "null" : $"\"{appliedAt}\"")}},
         "adjustmentId":{{(adjustmentId is { } aid ? $"\"{aid}\"" : "null")}},
         "movementId":{{(movementId is { } mid ? $"\"{mid}\"" : "null")}},
         "journalEntryId":{{(journalId is { } jid ? $"\"{jid}\"" : "null")}}}
        """;

    private static async Task<(StockViewModel Vm, List<string> Requests)> CreateAsync(int totalCount = 1,
        bool canAdjust = false, int kardexPages = 1, Func<HttpRequestMessage, HttpResponseMessage>? adjustment = null,
        Func<HttpRequestMessage, HttpResponseMessage>? counts = null, decimal? queryTotal = null)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Demo");
        session.SetTenantDetails(["inventory.kardex.read"], ["inventory"]);

        var requests = new List<string>();
        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(req =>
            {
                var url = req.RequestUri!.PathAndQuery;
                lock (requests)
                {
                    requests.Add(url);
                }

                if (counts is not null && url.StartsWith("/api/v1/stock/physical-counts", StringComparison.Ordinal))
                {
                    return counts(req);
                }

                if (url.Contains("/kardex", StringComparison.Ordinal))
                {
                    var payload = kardexPages > 1
                        ? KardexJson.Replace("\"totalCount\":2,\"page\":1",
                            (url.Contains("?page=2&", StringComparison.Ordinal) || url.Contains("&movementId=", StringComparison.Ordinal)) ? "\"totalCount\":51,\"page\":2" : "\"totalCount\":51,\"page\":1",
                            StringComparison.Ordinal)
                        : KardexJson;
                    return Json(HttpStatusCode.OK, payload);
                }

                if (adjustment is not null && url == "/api/v1/stock/adjustments")
                {
                    return adjustment(req);
                }

                return url.Contains("api/v1/warehouses", StringComparison.Ordinal)
                    ? Json(HttpStatusCode.OK, Warehouses)
                    : Json(HttpStatusCode.OK, Stock(url.Contains(Norte.ToString(), StringComparison.Ordinal) ? Norte : Principal, totalCount, queryTotal));
            }),
        };
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new StockViewModel(new InventoryApi(api), canAdjust);
        for (var i = 0; i < 100 && vm.Items.Count == 0; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        await WaitForIdleAsync(vm);
        return (vm, requests);
    }

    private static async Task WaitForIdleAsync(StockViewModel vm)
    {
        for (var i = 0; i < 100 && vm.IsBusy; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
