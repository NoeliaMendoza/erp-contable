using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.BuildingBlocks.Paging;
using ERP.DbMigrator;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Sales.Dtos;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class InventoryKitsVariantsAndPricingApiTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Kit_valida_ciclos_disponibilidad_venta_costo_promedio_y_devolucion_o_anulacion()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        await EnsureOpenYearAsync(andina, 2026);
        await ConfigurePostingAccountsAsync(andina);

        var unit = await CreateUnitAsync(andina);
        var warehouse = await GetDefaultWarehouseAsync(andina);

        // Dos componentes normales con stock y costos promedio distintos:
        // CompA: 10 u. a USD 3.00 (2 u. por kit -> alcanza para 5 kits)
        // CompB: 10 u. a USD 4.00 (3 u. por kit -> alcanza para 3 kits)
        var compA = await CreateProductAsync(andina, unit.Id, "Product", 6m, cost: 3m);
        var compB = await CreateProductAsync(andina, unit.Id, "Product", 8m, cost: 4m);
        var compC = await CreateProductAsync(andina, unit.Id, "Product", 2m, cost: 1m);
        await ReceiveStockAsync(api, warehouse.Id, new DateOnly(2026, 11, 10),
            (compA.Id, 10m, 3m),
            (compB.Id, 10m, 4m),
            (compC.Id, 10m, 1m));

        // 1. Crear kit válido (2 × CompA + 3 × CompB, costo promedio esperado = 2*3 + 3*4 = 18.00 por kit)
        var kitSku = $"KIT-{ShortCode()}";
        using var createKitRes = await andina.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest(
                kitSku,
                "Kit Escolar Completo",
                "Kit",
                unit.Id,
                25.00m,
                "ZeroRated",
                KitComponents:
                [
                    new SaveKitComponentRequest(compA.Id, 2m),
                    new SaveKitComponentRequest(compB.Id, 3m),
                ]),
            Ct);
        Assert.Equal(HttpStatusCode.Created, createKitRes.StatusCode);
        var kit = (await createKitRes.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        Assert.Equal("Kit", kit.Kind);
        Assert.False(kit.TracksInventory);
        Assert.Equal(2, kit.KitComponents!.Count);

        using var disableComponent = await andina.PutAsJsonAsync($"/api/v1/products/{compA.Id:D}",
            new SaveProductRequest(compA.Sku, compA.Name, "Product", unit.Id, 6m, "ZeroRated", TracksInventory: false), Ct);
        await AssertDomainErrorAsync(disableComponent, HttpStatusCode.Conflict, "kit_component_tracking_locked");

        // El kit NO aparece como saldo propio en existencias
        var stockReport = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={kit.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Empty(stockReport!.Items.Items);

        // 2. Validar prohibición de kit anidado, autorreferencia, ciclo y componente inexistente/ajeno
        using var nestedRes = await andina.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest($"KIT-N-{ShortCode()}", "Kit Anidado", "Kit", unit.Id, 30m, "ZeroRated",
                KitComponents: [new SaveKitComponentRequest(kit.Id, 1m)]),
            Ct);
        await AssertDomainErrorAsync(nestedRes, HttpStatusCode.UnprocessableEntity, "kit_nested_not_allowed");

        using var selfCycleRes = await andina.PutAsJsonAsync($"/api/v1/products/{kit.Id:D}",
            new SaveProductRequest(kit.Sku, kit.Name, "Kit", unit.Id, 25m, "ZeroRated",
                KitComponents: [new SaveKitComponentRequest(kit.Id, 1m)]),
            Ct);
        await AssertDomainErrorAsync(selfCycleRes, HttpStatusCode.UnprocessableEntity, "kit_cycle_detected");

        // Intentar convertir CompA (usado por Kit) en un Kit que contenga a Kit -> ciclo detectado
        using var indirectCycleRes = await andina.PutAsJsonAsync($"/api/v1/products/{compA.Id:D}",
            new SaveProductRequest(compA.Sku, compA.Name, "Kit", unit.Id, 10m, "ZeroRated",
                KitComponents: [new SaveKitComponentRequest(kit.Id, 1m)]),
            Ct);
        Assert.True(indirectCycleRes.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict);

        using var missingCompRes = await andina.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest($"KIT-M-{ShortCode()}", "Kit Fantasma", "Kit", unit.Id, 15m, "ZeroRated",
                KitComponents: [new SaveKitComponentRequest(Guid.NewGuid(), 1m)]),
            Ct);
        await AssertDomainErrorAsync(missingCompRes, HttpStatusCode.UnprocessableEntity, "kit_component_not_available");

        // 3. Consultar disponibilidad máxima del kit: min(floor(10/2)=5, floor(10/3)=3) = 3 kits, costo est. 18.00
        var availability = await andina.GetFromJsonAsync<KitAvailabilityResponse>(
            $"/api/v1/products/{kit.Id:D}/kit-availability?warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(3m, availability!.MaxAvailable);
        Assert.Equal(18.00m, availability.EstimatedUnitCost);

        // Aislamiento entre empresas: Pacífico no puede consultar el kit de Andina
        using var foreignKitAvail = await pacifico.GetAsync($"/api/v1/products/{kit.Id:D}/kit-availability", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignKitAvail.StatusCode);

        // 4. Falta de stock: intentar vender 4 kits (> 3 disponibles) falla y revierte todo
        var customer = await CreateCustomerAsync(andina);
        using var lackStockRes = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 11, 20),
                $"kit-lack:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(kit.Id, 4m)]),
            Ct);
        await AssertDomainErrorAsync(lackStockRes, HttpStatusCode.UnprocessableEntity, "inventory_insufficient_stock");

        // 5. Venta de 2 kits: descuenta 4 de CompA y 6 de CompB; costo total = 2 * 18.00 = 36.00
        using var saleRes = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 11, 20),
                $"kit-sale:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(kit.Id, 2m)]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, saleRes.StatusCode);
        var sale = (await saleRes.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        Assert.Equal(50.00m, sale.Total);
        var saleLine = Assert.Single(sale.Lines);
        Assert.Equal(2, saleLine.KitComponents!.Count);

        Assert.Equal(6m, await GetOnHandAsync(andina, warehouse.Id, compA.Sku));
        Assert.Equal(4m, await GetOnHandAsync(andina, warehouse.Id, compB.Sku));

        var availAfterSale = await andina.GetFromJsonAsync<KitAvailabilityResponse>(
            $"/api/v1/products/{kit.Id:D}/kit-availability?warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(1m, availAfterSale!.MaxAvailable); // min(floor(6/2)=3, floor(4/3)=1) = 1

        // 6. Editar la composición del kit para incluir CompC y verificar que la devolución parcial de la venta
        //    anterior revierte exactamente los componentes ENLAZADOS en la venta original (CompA y CompB, no CompC)
        using var editKitRes = await andina.PutAsJsonAsync($"/api/v1/products/{kit.Id:D}",
            new SaveProductRequest(
                kit.Sku,
                "Kit Escolar v2",
                "Kit",
                unit.Id,
                26.00m,
                "ZeroRated",
                KitComponents:
                [
                    new SaveKitComponentRequest(compA.Id, 1m),
                    new SaveKitComponentRequest(compC.Id, 2m),
                ]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, editKitRes.StatusCode);

        using var returnRes = await andina.PostAsJsonAsync($"/api/v1/sales/{sale.Id:D}/returns",
            new ReturnSaleRequest(
                Guid.CreateVersion7(),
                new DateOnly(2026, 11, 21),
                "Devolución parcial de 1 kit",
                true,
                [new ReturnSaleLineRequest(saleLine.Id, 1m)]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, returnRes.StatusCode);
        var partialReturn = (await returnRes.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!;
        Assert.Equal(18.00m, partialReturn.StockCost); // 1 kit original = 2*3 + 3*4 = 18.00
        Assert.Equal(8m, await GetOnHandAsync(andina, warehouse.Id, compA.Sku)); // 6 + 2
        Assert.Equal(7m, await GetOnHandAsync(andina, warehouse.Id, compB.Sku)); // 4 + 3
        Assert.Equal(10m, await GetOnHandAsync(andina, warehouse.Id, compC.Sku)); // intacto

        // 7. Nueva venta del kit editado (1 kit = 1 CompA + 2 CompC, costo = 3 + 2 = 5.00) y anulación completa
        using var sale2Res = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 11, 22),
                $"kit-sale2:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(kit.Id, 1m)]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, sale2Res.StatusCode);
        var sale2 = (await sale2Res.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        Assert.Equal(7m, await GetOnHandAsync(andina, warehouse.Id, compA.Sku));
        Assert.Equal(8m, await GetOnHandAsync(andina, warehouse.Id, compC.Sku));

        using var cancelRes = await andina.PostAsJsonAsync($"/api/v1/sales/{sale2.Id:D}/cancel",
            new CancelSaleRequest(Guid.CreateVersion7(), new DateOnly(2026, 11, 23), "Anulación de venta de kit", true),
            Ct);
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);
        var cancelled = (await cancelRes.Content.ReadFromJsonAsync<SaleCancellationResponse>(Ct))!;
        Assert.Equal(5.00m, cancelled.StockCost);
        Assert.Equal(8m, await GetOnHandAsync(andina, warehouse.Id, compA.Sku));
        Assert.Equal(10m, await GetOnHandAsync(andina, warehouse.Id, compC.Sku));

        // Kardex de CompA registra entrada inicial, salidas y devoluciones sin borrar movimientos
        var kardexA = await andina.GetFromJsonAsync<KardexResponse>(
            $"/api/v1/products/{compA.Id:D}/kardex?warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(5, kardexA!.Entries.TotalCount);
    }

    [Fact]
    public async Task Devolucion_mixta_respeta_lotes_del_kit_y_de_la_linea_suelta()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await EnsureOpenYearAsync(andina, 2026);
        await ConfigurePostingAccountsAsync(andina);
        var unit = await CreateUnitAsync(andina);
        var warehouse = await GetDefaultWarehouseAsync(andina);
        var customer = await CreateCustomerAsync(andina);
        using var componentResponse = await andina.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest($"LOTE-{ShortCode()}", "Componente por lotes", "Product", unit.Id, 6m, "ZeroRated", TrackingMode: "Lot"), Ct);
        Assert.Equal(HttpStatusCode.Created, componentResponse.StatusCode);
        var component = (await componentResponse.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        await ReceiveLotStockAsync(api, warehouse.Id, component.Id, "PRIMERO", new DateOnly(2027, 1, 1), 2m, 3m);
        await ReceiveLotStockAsync(api, warehouse.Id, component.Id, "SEGUNDO", new DateOnly(2027, 2, 1), 2m, 3m);

        using var kitResponse = await andina.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest($"KIT-{ShortCode()}", "Kit con lote", "Kit", unit.Id, 10m, "ZeroRated",
                KitComponents: [new SaveKitComponentRequest(component.Id, 1m)]), Ct);
        Assert.Equal(HttpStatusCode.Created, kitResponse.StatusCode);
        var kit = (await kitResponse.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        var date = new DateOnly(2026, 11, 20);
        using var saleResponse = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(customer.Id, date, $"kit-mixto:{Guid.NewGuid():D}", warehouse.Id,
                [new SaleLineRequest(kit.Id, 2m), new SaleLineRequest(component.Id, 2m)]), Ct);
        Assert.Equal(HttpStatusCode.OK, saleResponse.StatusCode);
        var sale = (await saleResponse.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var kitLine = Assert.Single(sale.Lines, line => line.ProductId == kit.Id);
        var looseLine = Assert.Single(sale.Lines, line => line.ProductId == component.Id);
        var route = $"/api/v1/sales/{sale.Id:D}/returns";
        var request = new ReturnSaleRequest(Guid.CreateVersion7(), date, "Parte del kit y del artículo", true,
            [new ReturnSaleLineRequest(kitLine.Id, 1m), new ReturnSaleLineRequest(looseLine.Id, 1m, [new("SEGUNDO", 1m)])]);
        using var wrong = await andina.PostAsJsonAsync(route, request with
        {
            Lines = [new ReturnSaleLineRequest(looseLine.Id, 1m, [new("PRIMERO", 1m)])],
        }, Ct);
        await AssertDomainErrorAsync(wrong, HttpStatusCode.UnprocessableEntity, "sale_return_lot_unavailable");
        using var returned = await andina.PostAsJsonAsync(route, request, Ct);
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);
        var correction = (await returned.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!;
        Assert.Equal(6m, correction.StockCost);
        using var replay = await andina.PostAsJsonAsync(route, request, Ct);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.True((await replay.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!.AlreadyProcessed);
        using var changedReplay = await andina.PostAsJsonAsync(route, request with
        {
            Lines = [new ReturnSaleLineRequest(kitLine.Id, 1m), new ReturnSaleLineRequest(looseLine.Id, 1m, [new("PRIMERO", 1m)])],
        }, Ct);
        await AssertDomainErrorAsync(changedReplay, HttpStatusCode.Conflict, "sale_return_idempotency_conflict");
        var balances = await andina.GetFromJsonAsync<ProductLotsResponse>(
            $"/api/v1/products/{component.Id:D}/lots?warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(2, balances!.Lots.Count);
        Assert.All(balances.Lots, lot => Assert.Equal(1m, lot.QuantityOnHand));
    }

    [Fact]
    public async Task Generacion_concurrente_acepta_una_combinacion_aunque_los_sku_sean_distintos()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var unit = await CreateUnitAsync(andina);
        var groupId = Guid.CreateVersion7();
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            using var response = await andina.PostAsJsonAsync("/api/v1/products/variants/generate",
                new GenerateVariantsRequest($"V-{ShortCode()}", "Variante concurrente", unit.Id, 5m, "ZeroRated",
                    [new VariantAttributeAxisRequest("COLOR", ["AZUL"])], groupId), Ct);
            return response.StatusCode;
        }));
        Assert.Single(results, status => status == HttpStatusCode.Created);
        Assert.Single(results, status => status == HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Variantes_generan_skus_unicos_rechazan_duplicados_y_aislan_stock_y_trazabilidad()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await EnsureOpenYearAsync(andina, 2026);
        await ConfigurePostingAccountsAsync(andina);

        var unit = await CreateUnitAsync(andina);
        var warehouse = await GetDefaultWarehouseAsync(andina);
        var baseCode = $"CAM-{ShortCode()}";

        // 1. Generar 4 variantes (Talla: S, M × Color: Azul, Blanco) con control por Lote y precios propios
        using var genRes = await andina.PostAsJsonAsync("/api/v1/products/variants/generate",
            new GenerateVariantsRequest(
                baseCode,
                "Camisa Corporativa",
                unit.Id,
                18.00m,
                "ZeroRated",
                [
                    new VariantAttributeAxisRequest("Talla", ["S", "M"]),
                    new VariantAttributeAxisRequest("Color", ["Azul", "Blanco"]),
                ],
                Cost: 10.00m,
                TrackingMode: "Lot",
                Overrides:
                [
                    new VariantItemOverrideRequest(
                        [new ProductVariantAttributeDto("Talla", "M"), new ProductVariantAttributeDto("Color", "Azul")],
                        Price: 20.50m,
                        Cost: 11.00m),
                ]),
            Ct);
        Assert.Equal(HttpStatusCode.Created, genRes.StatusCode);
        var generated = (await genRes.Content.ReadFromJsonAsync<GeneratedVariantsResponse>(Ct))!;
        Assert.Equal(4, generated.Variants.Count);

        var smallBlue = generated.Variants.Single(v => v.Sku == $"{baseCode}-S-AZUL");
        var mediumBlue = generated.Variants.Single(v => v.Sku == $"{baseCode}-M-AZUL");
        Assert.Equal(18.00m, smallBlue.Price);
        Assert.Equal(20.50m, mediumBlue.Price);
        Assert.Equal("Lot", smallBlue.TrackingMode);
        Assert.Equal(2, mediumBlue.VariantAttributes!.Count);

        // 2. SKU de variante duplicado se rechaza atómicamente (409 product_sku_duplicated)
        using var dupSkuRes = await andina.PostAsJsonAsync("/api/v1/products/variants/generate",
            new GenerateVariantsRequest(
                baseCode,
                "Camisa Duplicada",
                unit.Id,
                18.00m,
                "ZeroRated",
                [
                    new VariantAttributeAxisRequest("Talla", ["XL", "S"]),
                    new VariantAttributeAxisRequest("Color", ["Azul"]),
                ]),
            Ct);
        await AssertDomainErrorAsync(dupSkuRes, HttpStatusCode.Conflict, "product_sku_duplicated");

        // Verificar que tampoco se creó la variante XL-AZUL del lote fallido
        var searchXl = await andina.GetFromJsonAsync<PagedResult<ProductResponse>>(
            $"/api/v1/products?search={baseCode}-XL-AZUL", Ct);
        Assert.Empty(searchXl!.Items);

        // 3. Aislamiento de stock y trazabilidad entre variantes: recibir solo en S-AZUL deja M-AZUL en 0
        await ReceiveLotStockAsync(api, warehouse.Id, smallBlue.Id, "LOT-S1", new DateOnly(2027, 6, 30), 5m, 10m);

        Assert.Equal(5m, await GetOnHandAsync(andina, warehouse.Id, smallBlue.Sku));
        Assert.Equal(0m, await GetOnHandAsync(andina, warehouse.Id, mediumBlue.Sku));

        var customer = await CreateCustomerAsync(andina);
        using var sellEmptyVariant = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 11, 25),
                $"var-empty:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(mediumBlue.Id, 1m)]),
            Ct);
        await AssertDomainErrorAsync(sellEmptyVariant, HttpStatusCode.UnprocessableEntity, "inventory_insufficient_stock");

        using var sellStockedVariant = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 11, 25),
                $"var-ok:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(smallBlue.Id, 2m)]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, sellStockedVariant.StatusCode);
        Assert.Equal(3m, await GetOnHandAsync(andina, warehouse.Id, smallBlue.Sku));
        Assert.Equal(0m, await GetOnHandAsync(andina, warehouse.Id, mediumBlue.Sku));
    }

    [Fact]
    public async Task Listas_de_precios_filtran_vigencia_rechazan_duplicados_y_aislan_por_empresa()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var unit = await CreateUnitAsync(andina);
        var product = await CreateProductAsync(andina, unit.Id, "Product", 10m);
        var code = $"LISTA-{ShortCode()}";
        var activeDate = new DateOnly(2026, 11, 20);
        var path = "/api/v1/price-lists";
        var request = new SavePriceListRequest(code, "Mayoristas", ValidFrom: activeDate.AddDays(-3),
            ValidTo: activeDate.AddDays(3), Items: [new(product.Id, 5m, 7m)]);
        using var created = await andina.PostAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var list = (await created.Content.ReadFromJsonAsync<PriceListResponse>(Ct))!;
        var listPath = $"{path}/{list.Id:D}";
        Assert.Equal(code, (await andina.GetFromJsonAsync<PriceListResponse>(listPath, Ct))!.Code);
        using var foreign = await pacifico.GetAsync(listPath, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        var available = await andina.GetFromJsonAsync<PagedResult<PriceListResponse>>(
            $"{path}?search={code}&isActive=true&activeOn=2026-11-20", Ct);
        Assert.Equal(list.Id, Assert.Single(available!.Items).Id);
        var expired = await andina.GetFromJsonAsync<PagedResult<PriceListResponse>>($"{path}?search={code}&activeOn=2026-12-01", Ct);
        Assert.Empty(expired!.Items);

        using var duplicate = await andina.PostAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var missingProduct = await andina.PostAsJsonAsync(path, request with
        {
            Code = $"LISTA-{ShortCode()}",
            Items = [new(Guid.NewGuid(), 1m, 5m)],
        }, Ct);
        await AssertDomainErrorAsync(missingProduct, HttpStatusCode.UnprocessableEntity, "price_list_product_not_available");
        using var emptyList = await andina.PostAsJsonAsync(path, new SavePriceListRequest($"LISTA-{ShortCode()}", "Sin escalas"), Ct);
        Assert.Equal(HttpStatusCode.Created, emptyList.StatusCode);
        var empty = (await emptyList.Content.ReadFromJsonAsync<PriceListResponse>(Ct))!;
        using var duplicateUpdate = await andina.PutAsJsonAsync($"{path}/{empty.Id:D}", request, Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicateUpdate.StatusCode);

        var quoteUrl = $"{path}/suggested-price?productId={product.Id:D}&quantity=5&priceListId={list.Id:D}";
        var quote = await andina.GetFromJsonAsync<SuggestedPriceResponse>($"{quoteUrl}&date=2026-11-20", Ct);
        Assert.Equal(7m, quote!.SuggestedUnitPrice);
        using var deactivated = await andina.PatchAsJsonAsync($"{listPath}/status", new { isActive = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        Assert.False((await deactivated.Content.ReadFromJsonAsync<PriceListResponse>(Ct))!.IsActive);
        var baseQuote = await andina.GetFromJsonAsync<SuggestedPriceResponse>($"{quoteUrl}&date=2026-11-20", Ct);
        Assert.Equal(10m, baseQuote!.SuggestedUnitPrice);
        Assert.Null(baseQuote.AppliedPriceListId);
        var defaultDateQuote = await andina.GetFromJsonAsync<SuggestedPriceResponse>(quoteUrl, Ct);
        Assert.Equal(10m, defaultDateQuote!.SuggestedUnitPrice);
        using var invalidQuantity = await andina.GetAsync($"{path}/suggested-price?productId={product.Id:D}&quantity=0", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidQuantity.StatusCode);
    }

    [Fact]
    public async Task Lista_asignada_aplica_escalas_y_vigencia_congela_precio_y_bloquea_cambio_no_autorizado()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        using var consultaPacifico = api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        await EnsureOpenYearAsync(andina, 2026);
        await ConfigurePostingAccountsAsync(andina);

        var unit = await CreateUnitAsync(andina);
        var warehouse = await GetDefaultWarehouseAsync(andina);
        var product = await CreateProductAsync(andina, unit.Id, "Product", 10.00m, cost: 4.00m);
        await ReceiveStockAsync(api, warehouse.Id, new DateOnly(2026, 11, 1), (product.Id, 50m, 4.00m));

        // 1. Crear lista con vigencia [2026-11-01 .. 2026-11-30] y escalas: 1+ -> 9.00, 5+ -> 8.00, 20+ -> 7.25
        var listCode = $"MAY-{ShortCode()}";
        using var createListRes = await andina.PostAsJsonAsync("/api/v1/price-lists",
            new SavePriceListRequest(
                listCode,
                "Mayorista Noviembre",
                " Vigencia mensual con tramos ",
                new DateOnly(2026, 11, 1),
                new DateOnly(2026, 11, 30),
                [
                    new SavePriceListTierRequest(product.Id, 1m, 9.00m),
                    new SavePriceListTierRequest(product.Id, 5m, 8.00m),
                    new SavePriceListTierRequest(product.Id, 20m, 7.25m),
                ]),
            Ct);
        Assert.Equal(HttpStatusCode.Created, createListRes.StatusCode);
        var priceList = (await createListRes.Content.ReadFromJsonAsync<PriceListResponse>(Ct))!;
        Assert.Equal(3, priceList.Items.Count);

        // Permisos y aislamiento: rol Consulta no puede crear listas; Pacífico no ve listas de Andina ni puede asignarlas
        using var readOnlyCreate = await consultaPacifico.PostAsJsonAsync("/api/v1/price-lists",
            new SavePriceListRequest($"RO-{ShortCode()}", "Bloqueada"), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, readOnlyCreate.StatusCode);

        using var foreignListGet = await pacifico.GetAsync($"/api/v1/price-lists/{priceList.Id:D}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignListGet.StatusCode);

        using var foreignAssign = await pacifico.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("05", GenerateCedula(), "Cliente Pacífico", null, null, null, priceList.Id), Ct);
        await AssertDomainErrorAsync(foreignAssign, HttpStatusCode.UnprocessableEntity, "customer_price_list_not_available");

        // 2. Asignar lista al cliente de Andina y consultar precio sugerido según escala y vigencia
        using var customerRes = await andina.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("05", GenerateCedula(), "Distribuidora Norte", null, null, null, priceList.Id), Ct);
        Assert.Equal(HttpStatusCode.Created, customerRes.StatusCode);
        var customer = (await customerRes.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!;
        Assert.Equal(priceList.Id, customer.PriceListId);
        Assert.Equal(listCode, customer.PriceListCode);

        var quoteQty2 = await andina.GetFromJsonAsync<SuggestedSalePriceResponse>(
            $"/api/v1/sales/suggested-price?customerId={customer.Id:D}&productId={product.Id:D}&quantity=2&date=2026-11-15", Ct);
        Assert.Equal(9.00m, quoteQty2!.SuggestedUnitPrice);
        Assert.Equal(1m, quoteQty2.AppliedMinQuantity);
        Assert.Equal(priceList.Id, quoteQty2.PriceListId);

        var quoteQty6 = await andina.GetFromJsonAsync<SuggestedSalePriceResponse>(
            $"/api/v1/sales/suggested-price?customerId={customer.Id:D}&productId={product.Id:D}&quantity=6&date=2026-11-15", Ct);
        Assert.Equal(8.00m, quoteQty6!.SuggestedUnitPrice);
        Assert.Equal(5m, quoteQty6.AppliedMinQuantity);

        // Fuera de vigencia (diciembre): cae al precio base de ficha (10.00) y sin lista aplicada
        var quoteExpired = await andina.GetFromJsonAsync<SuggestedSalePriceResponse>(
            $"/api/v1/sales/suggested-price?customerId={customer.Id:D}&productId={product.Id:D}&quantity=6&date=2026-12-05", Ct);
        Assert.Equal(10.00m, quoteExpired!.SuggestedUnitPrice);
        Assert.Null(quoteExpired.PriceListId);

        // 3. Crear usuario vendedor CON sales.invoices.issue pero SIN sales.prices.override
        var sellerEmail = await CreateTenantSellerWithoutOverrideAsync(andina);
        using var sellerClient = api.ClientFor(sellerEmail, DevelopmentSeeder.TenantAndinaId);

        var sellerQuote = await sellerClient.GetFromJsonAsync<SuggestedSalePriceResponse>(
            $"/api/v1/sales/suggested-price?customerId={customer.Id:D}&productId={product.Id:D}&quantity=6&date=2026-11-15", Ct);
        Assert.False(sellerQuote!.CanOverridePrice);

        // Intento de cambio de precio sin permiso -> 403 Forbidden (sale_price_override_forbidden)
        using var unauthorizedOverride = await sellerClient.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 11, 15),
                $"price-forbid:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(product.Id, 6m, UnitPrice: 7.50m)]),
            Ct);
        await AssertDomainErrorAsync(unauthorizedOverride, HttpStatusCode.Forbidden, "sale_price_override_forbidden");
        Assert.Equal(50m, await GetOnHandAsync(andina, warehouse.Id, product.Sku));

        // Venta del mismo vendedor aceptando el precio sugerido -> 200 OK y congela lista, cantidad y precio final
        using var suggestedSaleRes = await sellerClient.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 11, 15),
                $"price-suggested:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(product.Id, 6m)]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, suggestedSaleRes.StatusCode);
        var suggestedSale = (await suggestedSaleRes.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var suggestedLine = Assert.Single(suggestedSale.Lines);
        Assert.Equal(priceList.Id, suggestedLine.PriceListId);
        Assert.Equal(listCode, suggestedLine.PriceListCode);
        Assert.Equal(6m, suggestedLine.Quantity);
        Assert.Equal(8.00m, suggestedLine.SuggestedUnitPrice);
        Assert.Equal(8.00m, suggestedLine.UnitPrice);
        Assert.False(suggestedLine.PriceOverridden);
        Assert.Equal(48.00m, suggestedSale.Total);

        // 4. Editar la lista después de la venta NO altera el precio congelado en la venta ya confirmada
        using var updateListRes = await andina.PutAsJsonAsync($"/api/v1/price-lists/{priceList.Id:D}",
            new SavePriceListRequest(
                listCode,
                "Mayorista Actualizada",
                null,
                new DateOnly(2026, 11, 1),
                new DateOnly(2026, 11, 30),
                [new SavePriceListTierRequest(product.Id, 5m, 6.50m)]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, updateListRes.StatusCode);

        var reloadedSale = await andina.GetFromJsonAsync<SaleResponse>($"/api/v1/sales/{suggestedSale.Id:D}", Ct);
        Assert.Equal(8.00m, Assert.Single(reloadedSale!.Lines).UnitPrice);

        // 5. Usuario con permiso sales.prices.override (Ana Administradora) modifica el precio y guarda auditoría en línea
        using var authorizedOverrideRes = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 11, 16),
                $"price-override:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(product.Id, 5m, UnitPrice: 6.00m)]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, authorizedOverrideRes.StatusCode);
        var overriddenSale = (await authorizedOverrideRes.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var overriddenLine = Assert.Single(overriddenSale.Lines);
        Assert.Equal(priceList.Id, overriddenLine.PriceListId);
        Assert.Equal(6.50m, overriddenLine.SuggestedUnitPrice);
        Assert.Equal(6.00m, overriddenLine.UnitPrice);
        Assert.True(overriddenLine.PriceOverridden);
        Assert.Equal(30.00m, overriddenSale.Total);

        // 6. Venta fuera de vigencia de la lista aplica el precio base del artículo (10.00)
        using var outOfValiditySaleRes = await sellerClient.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(
                customer.Id,
                new DateOnly(2026, 12, 5),
                $"price-outdate:{Guid.NewGuid():D}",
                warehouse.Id,
                [new SaleLineRequest(product.Id, 5m)]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, outOfValiditySaleRes.StatusCode);
        var outOfValiditySale = (await outOfValiditySaleRes.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var outOfValidityLine = Assert.Single(outOfValiditySale.Lines);
        Assert.Null(outOfValidityLine.PriceListId);
        Assert.Equal(10.00m, outOfValidityLine.UnitPrice);
    }

    private async Task<string> CreateTenantSellerWithoutOverrideAsync(HttpClient adminClient)
    {
        var email = $"vendedor.inv07.{Guid.NewGuid():N}@demo.local";
        await using (var connection = new NpgsqlConnection(db.MigratorConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO platform.users (id, email, display_name, is_active, created_at_utc)
                VALUES (@id, @email, @name, TRUE, @now)
                """, connection);
            cmd.Parameters.AddWithValue("id", Guid.CreateVersion7());
            cmd.Parameters.AddWithValue("email", email);
            cmd.Parameters.AddWithValue("name", "Vendedor Sin Cambio Precio");
            cmd.Parameters.AddWithValue("now", DateTimeOffset.UtcNow);
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        using var inviteRes = await adminClient.PostAsJsonAsync("/api/v1/tenant/users", new InviteUserRequest(email), Ct);
        Assert.Equal(HttpStatusCode.Created, inviteRes.StatusCode);
        var member = (await inviteRes.Content.ReadFromJsonAsync<TenantUserResponse>(Ct))!;

        using var roleRes = await adminClient.PostAsJsonAsync("/api/v1/tenant/roles",
            new SaveRoleRequest($"VentasBase-{ShortCode()}", ["sales.invoices.issue", "sales.invoices.read", "sales.customers.read"]), Ct);
        Assert.Equal(HttpStatusCode.Created, roleRes.StatusCode);
        var role = (await roleRes.Content.ReadFromJsonAsync<RoleResponse>(Ct))!;

        using var assignRes = await adminClient.PutAsJsonAsync(
            $"/api/v1/tenant/users/{member.MembershipId:D}/roles",
            new AssignRolesRequest([role.Id]),
            Ct);
        Assert.Equal(HttpStatusCode.OK, assignRes.StatusCode);
        return email;
    }

    private static async Task EnsureOpenYearAsync(HttpClient client, int year)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounting/periods/generate-year", new { year }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task ConfigurePostingAccountsAsync(HttpClient client)
    {
        var suffix = ShortCode();
        (string Function, string Code, string Name, string Kind, string Balance)[] accounts =
        [
            ("Cash", $"CAJ-{suffix}", "Caja INV07", "Asset", "Debit"),
            ("Revenue", $"VEN-{suffix}", "Ventas INV07", "Income", "Credit"),
            ("Inventory", $"INV-{suffix}", "Inventario INV07", "Asset", "Debit"),
            ("CostOfGoodsSold", $"COS-{suffix}", "Costo INV07", "Expense", "Debit"),
            ("VatPayable", $"IVA-{suffix}", "IVA INV07", "Liability", "Credit"),
            ("AccountsReceivable", $"CXC-{suffix}", "CxC INV07", "Asset", "Debit"),
        ];

        foreach (var acc in accounts)
        {
            using var createRes = await client.PostAsJsonAsync("/api/v1/accounts",
                new SaveAccountRequest(acc.Code, acc.Name, acc.Kind, acc.Balance, null, true), Ct);
            Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
            using var mapRes = await client.PutAsJsonAsync($"/api/v1/accounting/posting-accounts/{acc.Function}",
                new { accountCode = acc.Code }, Ct);
            Assert.Equal(HttpStatusCode.OK, mapRes.StatusCode);
        }
    }

    private static async Task<UnitResponse> CreateUnitAsync(HttpClient client)
    {
        var code = $"U{ShortCode()[..6]}";
        using var res = await client.PostAsJsonAsync("/api/v1/units", new SaveUnitRequest(code, "Unidad prueba"), Ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<UnitResponse>(Ct))!;
    }

    private static async Task<ProductResponse> CreateProductAsync(
        HttpClient client, Guid unitId, string kind, decimal price, decimal? cost = null)
    {
        var sku = $"P-{ShortCode()}";
        using var res = await client.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest(sku, $"Artículo {sku}", kind, unitId, price, "ZeroRated", Cost: cost), Ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
    }

    private static async Task<WarehouseResponse> GetDefaultWarehouseAsync(HttpClient client)
    {
        var list = await client.GetFromJsonAsync<List<WarehouseResponse>>("/api/v1/warehouses", Ct);
        return list!.Single(w => w.IsDefault);
    }

    private static async Task ReceiveStockAsync(
        ErpApiFactory api,
        Guid warehouseId,
        DateOnly date,
        params (Guid ProductId, decimal Quantity, decimal UnitCost)[] lines)
    {
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var movements = scope.ServiceProvider.GetRequiredService<IInventoryMovementService>();
        var receiptId = Guid.CreateVersion7();
        await movements.RegisterAsync(new InventoryMovementRequest(
            $"purchases:receipt:{receiptId:D}",
            "purchases",
            "receipt",
            receiptId,
            warehouseId,
            InventoryMovementKind.Entrada,
            date,
            lines.Select(l => new InventoryMovementLine(l.ProductId, l.Quantity, l.UnitCost)).ToList()), Ct);
    }

    private static async Task ReceiveLotStockAsync(
        ErpApiFactory api,
        Guid warehouseId,
        Guid productId,
        string lotCode,
        DateOnly expirationDate,
        decimal quantity,
        decimal unitCost)
    {
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var movements = scope.ServiceProvider.GetRequiredService<IInventoryMovementService>();
        var receiptId = Guid.CreateVersion7();
        await movements.RegisterAsync(new InventoryMovementRequest(
            $"purchases:receipt:{receiptId:D}",
            "purchases",
            "receipt",
            receiptId,
            warehouseId,
            InventoryMovementKind.Entrada,
            new DateOnly(2026, 11, 10),
            [new InventoryMovementLine(productId, quantity, unitCost, [new InventoryLotAllocation(lotCode, quantity, expirationDate)])]), Ct);
    }

    private static async Task<decimal> GetOnHandAsync(HttpClient client, Guid warehouseId, string sku)
    {
        var stock = await client.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={Uri.EscapeDataString(sku)}&warehouseId={warehouseId:D}", Ct);
        return stock!.Items.Items.Single(i => i.Sku == sku).QuantityOnHand;
    }

    private static async Task<CustomerResponse> CreateCustomerAsync(HttpClient client)
    {
        using var res = await client.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("05", GenerateCedula(), "Cliente INV07", null, null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!;
    }

    private static string GenerateCedula()
    {
        var digits = new int[10];
        digits[0] = 1;
        digits[1] = 7;
        digits[2] = Random.Shared.Next(0, 6);
        for (var i = 3; i < 9; i++)
        {
            digits[i] = Random.Shared.Next(0, 10);
        }

        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            var w = digits[i] * (i % 2 == 0 ? 2 : 1);
            sum += w > 9 ? w - 9 : w;
        }

        digits[9] = (10 - sum % 10) % 10;
        return string.Concat(digits);
    }

    private static async Task AssertDomainErrorAsync(HttpResponseMessage response, HttpStatusCode expectedStatus, string expectedCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>(Ct);
        Assert.Equal(expectedCode, json!["code"].GetString());
    }

    private static string ShortCode() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
}
