using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.DbMigrator;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.IntegrationTests.Api;

/// <summary>
/// INV-03: bodegas, entradas, salidas, existencias y kardex contra PostgreSQL real con RLS (ACUERDO-01).
/// Los movimientos se registran con el contrato <see cref="IInventoryMovementService"/>, como lo harán Compras y Ventas;
/// las existencias y el kardex se leen por HTTP. Cada prueba crea sus propios artículos.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class InventoryStockApiTests(PostgresFixture db) : IAsyncLifetime
{
    private static readonly Guid Andina = DevelopmentSeeder.TenantAndinaId;
    private static readonly Guid Pacifico = DevelopmentSeeder.TenantPacificoId;
    private static readonly DateOnly Today = new(2026, 11, 20);

    private ErpApiFactory _api = null!;
    private HttpClient _ana = null!;
    private HttpClient _bruno = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _api = new ErpApiFactory(db);
        _ana = _api.ClientFor(DevelopmentSeeder.AnaEmail, Andina);
        _bruno = _api.ClientFor(DevelopmentSeeder.BrunoEmail, Pacifico);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    // ── Ayudas ───────────────────────────────────────────────────────────────────────────────

    private static string NewCode(string prefix) => (prefix + Guid.NewGuid().ToString("N")[..6]).ToUpperInvariant();

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        Assert.Equal(expected, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<ProductResponse> CreateProductAsync(HttpClient client, string kind = "Product",
        decimal? minStock = null, string? trackingMode = null)
    {
        var unit = await ReadAsync<UnitResponse>(
            await client.PostAsJsonAsync("/api/v1/units", new SaveUnitRequest(NewCode("U"), "Unidad"), Ct), HttpStatusCode.Created);
        var request = new SaveProductRequest(NewCode("P"), "Artículo " + kind, kind, unit.Id, 5m, "ZeroRated",
            MinStock: minStock, TrackingMode: trackingMode);
        return await ReadAsync<ProductResponse>(await client.PostAsJsonAsync("/api/v1/products", request, Ct), HttpStatusCode.Created);
    }

    private static async Task<WarehouseResponse> DefaultWarehouseAsync(HttpClient client) =>
        (await ReadAsync<List<WarehouseResponse>>(await client.GetAsync("/api/v1/warehouses", Ct))).Single(w => w.IsDefault);

    [Fact]
    public async Task Lotes_FEFO_excluye_vencidos_y_devuelve_al_lote_original()
    {
        var product = await CreateProductAsync(_ana, trackingMode: "Lot");
        var warehouse = await DefaultWarehouseAsync(_ana);
        var otherWarehouse = await DefaultWarehouseAsync(_bruno);
        var receipt = Entrada(warehouse.Id, (product.Id, 6m, 4m)) with
        {
            Lines = [new InventoryMovementLine(product.Id, 6m, 4m,
            [
                new("TARDIO", 2m, Today.AddDays(5)),
                new("VENCIDO", 2m, Today.AddDays(-1)),
                new("PROXIMO", 2m, Today.AddDays(1)),
            ])],
        };
        await RegisterAsync(Andina, receipt);

        var fefo = await ReadAsync<FefoProposalResponse>(await _ana.GetAsync(
            $"/api/v1/products/{product.Id}/fefo?warehouseId={warehouse.Id}&quantity=3&date={Today:yyyy-MM-dd}", Ct));
        Assert.Equal(["PROXIMO", "TARDIO"], fefo.Allocations.Select(a => a.LotCode));
        Assert.Equal(3m, fefo.AllocatedQuantity);
        Assert.Equal([2m, 1m], fefo.Allocations.Select(a => a.AllocatedQuantity));
        var shortFefo = await ReadAsync<FefoProposalResponse>(await _ana.GetAsync(
            $"/api/v1/products/{product.Id}/fefo?warehouseId={warehouse.Id}&quantity=9&date={Today:yyyy-MM-dd}", Ct));
        Assert.Equal(4m, shortFefo.AllocatedQuantity);
        using (var invalidFefo = await _ana.GetAsync($"/api/v1/products/{product.Id}/fefo?quantity=0", Ct))
        {
            Assert.Equal("inventory_quantity_invalid", await ProblemCodeAsync(invalidFefo));
        }

        var available = await ReadAsync<ProductLotsResponse>(await _ana.GetAsync(
            $"/api/v1/products/{product.Id}/lots?warehouseId={warehouse.Id}&onlyAvailable=true&asOf={Today:yyyy-MM-dd}", Ct));
        Assert.Equal(["PROXIMO", "TARDIO"], available.Lots.Select(l => l.LotCode));
        var receiptKardex = await ReadAsync<KardexResponse>(
            await _ana.GetAsync($"/api/v1/products/{product.Id}/kardex?warehouseId={warehouse.Id}", Ct));
        Assert.Equal(3, Assert.Single(receiptKardex.Entries.Items).Lots!.Count);

        var sale = Salida(warehouse.Id, (product.Id, 1m));
        Assert.Equal("inventory_lot_expired", await RejectedCodeAsync(Andina, sale with
        {
            Lines = [new InventoryMovementLine(product.Id, 1m, null, [new("VENCIDO", 1m)])],
        }));
        var result = await RegisterAsync(Andina, sale);
        Assert.Equal("PROXIMO", Assert.Single(Assert.Single(result.Lines!).Lots).LotCode);
        Assert.Equal(4m, result.TotalCost);

        var correction = new InventoryReturnRequest(Guid.CreateVersion7(), result.MovementId, "sales", Today,
            [new InventoryReturnLine(product.Id, 1m)]);
        var returned = await RegisterReturnAsync(correction);
        Assert.Equal("PROXIMO", Assert.Single(Assert.Single(returned.Lines!).Lots).LotCode);
        var replay = await RegisterReturnAsync(correction);
        Assert.True(replay.AlreadyProcessed);
        Assert.Equal(returned.MovementId, replay.MovementId);

        var emptyWarehouse = await ReadAsync<WarehouseResponse>(await _ana.PostAsJsonAsync("/api/v1/warehouses",
            new CreateWarehouseRequest(NewCode("B"), "Bodega sin recepción"), Ct), HttpStatusCode.Created);
        var isolatedLots = await ReadAsync<ProductLotsResponse>(
            await _ana.GetAsync($"/api/v1/products/{product.Id}/lots?warehouseId={emptyWarehouse.Id}", Ct));
        Assert.Empty(isolatedLots.Lots);

        await RegisterAsync(Andina, Salida(warehouse.Id, (product.Id, 2m)));
        Assert.Equal("inventory_lot_insufficient_stock", await RejectedCodeAsync(Andina,
            Salida(warehouse.Id, (product.Id, 1m)) with
            {
                Lines = [new InventoryMovementLine(product.Id, 1m, null, [new("PROXIMO", 1m)])],
            }));

        using var foreign = await _bruno.GetAsync($"/api/v1/products/{product.Id}/lots?warehouseId={otherWarehouse.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Fact]
    public async Task Una_serie_unica_solo_se_despacha_una_vez_y_vuelve_con_la_devolucion()
    {
        var product = await CreateProductAsync(_ana, trackingMode: "Serial");
        var warehouse = await DefaultWarehouseAsync(_ana);
        var receipt = Entrada(warehouse.Id, (product.Id, 2m, 5m)) with
        {
            Lines = [new InventoryMovementLine(product.Id, 2m, 5m, SerialNumbers: ["A-1", "A-2"])],
        };
        await RegisterAsync(Andina, receipt);
        Assert.Equal("inventory_serial_duplicated", await RejectedCodeAsync(Andina,
            Entrada(warehouse.Id, (product.Id, 1m, 5m)) with
            {
                Lines = [new InventoryMovementLine(product.Id, 1m, 5m, SerialNumbers: ["a-1"])],
            }));

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try
            {
                return (Result: await RegisterAsync(Andina, Salida(warehouse.Id, (product.Id, 1m)) with
                {
                    Lines = [new InventoryMovementLine(product.Id, 1m, null, SerialNumbers: ["A-1"])],
                }), Error: (string?)null);
            }
            catch (DomainException ex)
            {
                return (Result: (InventoryMovementResult?)null, Error: ex.Code);
            }
        }));
        Assert.Single(results, result => result.Error == "inventory_serial_already_sold");
        var sold = Assert.Single(results, result => result.Result is not null).Result!;
        var correction = new InventoryReturnRequest(Guid.CreateVersion7(), sold.MovementId, "sales", Today,
            [new InventoryReturnLine(product.Id, 1m, SerialNumbers: ["A-1"])]);
        var returned = await RegisterReturnAsync(correction);
        Assert.Equal("A-1", Assert.Single(Assert.Single(returned.Lines!).SerialNumbers));
        Assert.Equal(2m, (await StockOfAsync(_ana, product)).QuantityOnHand);

        var serials = await ReadAsync<ProductSerialsResponse>(await _ana.GetAsync(
            $"/api/v1/products/{product.Id}/serials?warehouseId={warehouse.Id}&status=available", Ct));
        Assert.Equal(["A-1", "A-2"], serials.Serials.Select(s => s.SerialNumber));
        Assert.Equal(warehouse.Id, serials.Warehouse!.Id);
        var all = await ReadAsync<ProductSerialsResponse>(await _ana.GetAsync($"/api/v1/products/{product.Id}/serials", Ct));
        Assert.Equal(2, all.Serials.Count);
        Assert.Null(all.Warehouse);
        var soldSerials = await ReadAsync<ProductSerialsResponse>(await _ana.GetAsync(
            $"/api/v1/products/{product.Id}/serials?status=Sold", Ct));
        Assert.Empty(soldSerials.Serials);
        using (var invalidStatus = await _ana.GetAsync($"/api/v1/products/{product.Id}/serials?status=1", Ct))
        {
            Assert.Equal("inventory_serial_status_invalid", await ProblemCodeAsync(invalidStatus));
        }

        using (var unknownWarehouse = await _ana.GetAsync($"/api/v1/products/{product.Id}/serials?warehouseId={Guid.NewGuid()}", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknownWarehouse.StatusCode);
        }

        using (var serialFefo = await _ana.GetAsync($"/api/v1/products/{product.Id}/fefo?quantity=1", Ct))
        {
            Assert.Equal("inventory_lot_not_enabled", await ProblemCodeAsync(serialFefo));
        }

        var kardex = await ReadAsync<KardexResponse>(
            await _ana.GetAsync($"/api/v1/products/{product.Id}/kardex?warehouseId={warehouse.Id}", Ct));
        Assert.Contains(kardex.Entries.Items, entry => entry.Serials is { Count: 2 });
    }

    [Fact]
    public async Task Ajuste_json_sin_tipo_devuelve_400()
    {
        var body = JsonSerializer.SerializeToNode(new StockAdjustmentRequest(Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), InventoryMovementKind.Entrada, Today, 2m, 3m, "Conteo", "5.01"),
            JsonSerializerOptions.Web)!.AsObject();
        Assert.True(body.Remove("kind"));
        using var response = await _ana.PostAsJsonAsync("/api/v1/stock/adjustments", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Ajuste_con_asiento_reintenta_tras_cerrar_y_rechaza_cambios_de_motivo()
    {
        const string mapPath = "/api/v1/accounting/posting-accounts";
        var map = await _ana.GetFromJsonAsync<List<PostingAccountResponse>>(mapPath, Ct);
        var previous = Assert.Single(map!, m => m.Function == "Inventory").AccountCode;
        var inventoryCode = NewCode("INV");
        var offsetCode = NewCode("CON");
        foreach (var code in new[] { inventoryCode, offsetCode })
        {
            using var account = await _ana.PostAsJsonAsync("/api/v1/accounts", new SaveAccountRequest(code, code, "Asset", "Debit", null, true), Ct);
            account.EnsureSuccessStatusCode();
        }

        using var assigned = await _ana.PutAsJsonAsync($"{mapPath}/Inventory", new { accountCode = inventoryCode }, Ct);
        assigned.EnsureSuccessStatusCode();
        try
        {
            var date = new DateOnly(2088, 9, 10);
            var period = await ReadAsync<AccountingPeriodResponse>(
                await _ana.PostAsJsonAsync("/api/v1/accounting/periods", new { year = date.Year, month = date.Month }, Ct), HttpStatusCode.Created);
            var product = await CreateProductAsync(_ana);
            var warehouse = await DefaultWarehouseAsync(_ana);
            const string path = "/api/v1/stock/adjustments";
            var request = new StockAdjustmentRequest(Guid.CreateVersion7(), warehouse.Id, product.Id,
                InventoryMovementKind.Entrada, date, 2m, 3m, "Diferencia de conteo", offsetCode);
            using var invalid = await _ana.PostAsJsonAsync(path, request with { OffsetAccountCode = inventoryCode }, Ct);
            Assert.Equal("inventory_adjustment_same_account", await ProblemCodeAsync(invalid));
            using var response = await _ana.PostAsJsonAsync(path, request, Ct);
            var adjustment = await ReadAsync<StockAdjustmentResponse>(response);
            var journal = await _ana.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{adjustment.JournalEntryId}", Ct);
            Assert.Equal(6m, Assert.Single(journal!.Lines, l => l.AccountCode == inventoryCode).Debit);
            Assert.Equal(6m, Assert.Single(journal.Lines, l => l.AccountCode == offsetCode).Credit);

            using var closed = await _ana.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/close", new { reason = "Cierre de prueba" }, Ct);
            closed.EnsureSuccessStatusCode();
            using var retry = await _ana.PostAsJsonAsync(path, request, Ct);
            Assert.Equal(adjustment with { AlreadyProcessed = true }, await ReadAsync<StockAdjustmentResponse>(retry));
            using var conflict = await _ana.PostAsJsonAsync(path, request with { Reason = "Otro motivo" }, Ct);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var kardex = await _ana.GetFromJsonAsync<KardexResponse>($"/api/v1/products/{product.Id}/kardex", Ct);
            Assert.Equal(2m, kardex!.QuantityOnHand);
            Assert.Single(kardex.Entries.Items);
        }
        finally
        {
            using var restored = previous is null
                ? await _ana.DeleteAsync($"{mapPath}/Inventory", Ct)
                : await _ana.PutAsJsonAsync($"{mapPath}/Inventory", new { accountCode = previous }, Ct);
            restored.EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task Ajuste_sin_motivo_devuelve_422()
    {
        var request = new StockAdjustmentRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            InventoryMovementKind.Entrada, Today, 2m, 3m, "   ", "5.01");
        using var response = await _ana.PostAsJsonAsync("/api/v1/stock/adjustments", request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("inventory_adjustment_reason_required", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Ajuste_sin_periodo_abierto_no_deja_movimiento_de_inventario()
    {
        var product = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);
        var request = new StockAdjustmentRequest(Guid.CreateVersion7(), warehouse.Id, product.Id,
            InventoryMovementKind.Entrada, new DateOnly(2095, 1, 1), 2m, 3m, "Diferencia de conteo", "5.01");
        using var response = await _ana.PostAsJsonAsync("/api/v1/stock/adjustments", request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("period_not_found", await ProblemCodeAsync(response));
        var kardex = await ReadAsync<KardexResponse>(
            await _ana.GetAsync($"/api/v1/products/{product.Id}/kardex?warehouseId={warehouse.Id}", Ct));
        Assert.Empty(kardex.Entries.Items);
        Assert.Equal(0m, kardex.QuantityOnHand);
    }

    [Fact]
    public async Task Devolucion_parcial_restaura_el_costo_original_y_limita_la_cantidad_acumulada()
    {
        var product = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);
        await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 10m, 3m)));
        var original = await RegisterAsync(Andina, Salida(warehouse.Id, (product.Id, 4m)));
        var request = new InventoryReturnRequest(Guid.CreateVersion7(), original.MovementId, "sales", Today,
            [new InventoryReturnLine(product.Id, 2m)]);

        var returned = await RegisterReturnAsync(request);
        Assert.Equal(6m, returned.TotalCost);
        Assert.Equal(returned with { AlreadyProcessed = true }, await RegisterReturnAsync(request));
        var exceeded = await Assert.ThrowsAsync<DomainException>(() => RegisterReturnAsync(
            request with { CorrectionId = Guid.CreateVersion7(), Lines = [new InventoryReturnLine(product.Id, 3m)] }));
        Assert.Equal("inventory_return_quantity_exceeded", exceeded.Code);

        var kardex = await ReadAsync<KardexResponse>(
            await _ana.GetAsync($"/api/v1/products/{product.Id}/kardex?warehouseId={warehouse.Id}", Ct));
        Assert.Equal(8m, kardex.QuantityOnHand);
        Assert.Equal(3m, kardex.AverageCost);
        var entry = Assert.Single(kardex.Entries.Items, l => l.MovementId == returned.MovementId);
        Assert.Equal(original.MovementId, entry.SourceDocumentId);
        Assert.Equal(2m, entry.QuantityIn);
    }

    private async Task<InventoryMovementResult> RegisterReturnAsync(InventoryReturnRequest request)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<TenantSession>().ConfirmTenant(Andina, []);
        var inventory = services.GetRequiredService<InventoryDbContext>();
        return await inventory.InSharedTenantTransactionAsync(services.GetRequiredService<SharedTenantTransactionContext>(),
            ct => services.GetRequiredService<IInventoryReturnService>().RegisterReturnAsync(request, ct), Ct);
    }

    private static InventoryMovementRequest Entrada(Guid warehouseId, params (Guid ProductId, decimal Quantity, decimal Cost)[] lines)
    {
        var id = Guid.CreateVersion7();
        return new InventoryMovementRequest($"purchases:receipt:{id:D}", "purchases", "receipt", id, warehouseId,
            InventoryMovementKind.Entrada, Today, lines.Select(l => new InventoryMovementLine(l.ProductId, l.Quantity, l.Cost)).ToList());
    }

    private static InventoryMovementRequest Salida(Guid warehouseId, params (Guid ProductId, decimal Quantity)[] lines)
    {
        var id = Guid.CreateVersion7();
        return new InventoryMovementRequest($"sales:invoice:{id:D}", "sales", "invoice", id, warehouseId,
            InventoryMovementKind.Salida, Today, lines.Select(l => new InventoryMovementLine(l.ProductId, l.Quantity, null)).ToList());
    }

    /// <summary>Llama al contrato como lo hace otro módulo: en su propio alcance, con la empresa ya resuelta.</summary>
    private async Task<InventoryMovementResult> RegisterAsync(Guid tenantId, InventoryMovementRequest request)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(tenantId, []);
        return await scope.ServiceProvider.GetRequiredService<IInventoryMovementService>().RegisterAsync(request, Ct);
    }

    private async Task<string> RejectedCodeAsync(Guid tenantId, InventoryMovementRequest request) =>
        (await Assert.ThrowsAnyAsync<DomainException>(() => RegisterAsync(tenantId, request))).Code;

    private async Task<StockItemResponse> StockOfAsync(HttpClient client, ProductResponse product, Guid? warehouseId = null)
    {
        var query = $"/api/v1/stock?search={product.Sku}" + (warehouseId is null ? string.Empty : $"&warehouseId={warehouseId}");
        var report = await ReadAsync<StockReportResponse>(await client.GetAsync(query, Ct));
        return report.Items.Items.Single(i => i.ProductId == product.Id);
    }

    // ── Ejemplo de la tarea y costo promedio ─────────────────────────────────────────────────

    [Fact]
    public async Task Entrada_10_a_3_y_salida_4_dejan_6_con_costo_de_salida_12()
    {
        var product = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);

        var entrada = await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 10m, 3m)));
        var salida = await RegisterAsync(Andina, Salida(warehouse.Id, (product.Id, 4m)));

        Assert.Equal(30m, entrada.TotalCost);
        Assert.Equal(12m, salida.TotalCost);
        Assert.False(salida.AlreadyProcessed);

        var stock = await StockOfAsync(_ana, product);
        Assert.Equal(6m, stock.QuantityOnHand);
        Assert.Equal(3m, stock.AverageCost);
        Assert.Equal(18m, stock.TotalValue);

        var kardex = await ReadAsync<KardexResponse>(await _ana.GetAsync($"/api/v1/products/{product.Id}/kardex", Ct));
        Assert.Equal(warehouse.Id, kardex.Warehouse.Id);
        Assert.Collection(kardex.Entries.Items,
            e => Assert.Equal(("Entrada", 10m, 0m, 30m, 10m), (e.Kind, e.QuantityIn, e.QuantityOut, e.LineCost, e.QuantityAfter!.Value)),
            e => Assert.Equal(("Salida", 0m, 4m, 12m, 6m), (e.Kind, e.QuantityIn, e.QuantityOut, e.LineCost, e.QuantityAfter!.Value)));
    }

    [Fact]
    public async Task Segunda_entrada_recalcula_el_promedio_movil()
    {
        var product = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);
        await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 10m, 3m)));
        await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 10m, 4m)));

        var salida = await RegisterAsync(Andina, Salida(warehouse.Id, (product.Id, 5m)));

        Assert.Equal(17.50m, salida.TotalCost);
        Assert.Equal(3.5m, (await StockOfAsync(_ana, product)).AverageCost);
    }

    [Fact]
    public async Task Articulo_sin_movimientos_aparece_con_existencia_cero_y_bajo_minimo()
    {
        var product = await CreateProductAsync(_ana, minStock: 2m);

        var stock = await StockOfAsync(_ana, product);

        Assert.Equal(0m, stock.QuantityOnHand);
        Assert.True(stock.BelowMinimum);
    }

    [Fact]
    public async Task Filtro_belowMinimum_devuelve_solo_articulos_bajo_minimo()
    {
        var below = await CreateProductAsync(_ana, minStock: 2m);
        var above = await CreateProductAsync(_ana, minStock: 2m);
        var warehouse = await DefaultWarehouseAsync(_ana);
        await RegisterAsync(Andina, Entrada(warehouse.Id, (above.Id, 3m, 2m)));

        var report = await ReadAsync<StockReportResponse>(
            await _ana.GetAsync($"/api/v1/stock?belowMinimum=true&search={below.Sku}", Ct));

        Assert.Equal(1, report.Items.TotalCount);
        Assert.Equal(below.Id, Assert.Single(report.Items.Items).ProductId);
        Assert.True(report.Items.Items[0].BelowMinimum);
    }

    // ── Sin stock negativo y concurrencia ────────────────────────────────────────────────────

    [Fact]
    public async Task Salida_sin_existencia_suficiente_se_rechaza_completa()
    {
        var a = await CreateProductAsync(_ana);
        var b = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);
        await RegisterAsync(Andina, Entrada(warehouse.Id, (a.Id, 5m, 2m), (b.Id, 1m, 2m)));

        var code = await RejectedCodeAsync(Andina, Salida(warehouse.Id, (a.Id, 2m), (b.Id, 3m)));

        Assert.Equal("inventory_insufficient_stock", code);
        Assert.Equal(5m, (await StockOfAsync(_ana, a)).QuantityOnHand);
        Assert.Equal(1m, (await StockOfAsync(_ana, b)).QuantityOnHand);
    }

    [Fact]
    public async Task Dos_ventas_simultaneas_no_consumen_la_misma_ultima_unidad()
    {
        var product = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);
        await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 1m, 3m)));

        var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try
            {
                await RegisterAsync(Andina, Salida(warehouse.Id, (product.Id, 1m)));
                return "ok";
            }
            catch (DomainException ex)
            {
                return ex.Code;
            }
        }));

        Assert.Single(attempts, a => a == "ok");
        Assert.All(attempts.Where(a => a != "ok"), a => Assert.Equal("inventory_insufficient_stock", a));
        Assert.Equal(0m, (await StockOfAsync(_ana, product)).QuantityOnHand);
    }

    // ── Idempotencia ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Reintento_devuelve_el_movimiento_y_el_costo_originales()
    {
        var product = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);
        await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 10m, 3m)));
        var salida = Salida(warehouse.Id, (product.Id, 4m));
        var first = await RegisterAsync(Andina, salida);

        await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 10m, 9m)));
        var retry = await RegisterAsync(Andina, salida);

        Assert.True(retry.AlreadyProcessed);
        Assert.Equal(first.MovementId, retry.MovementId);
        Assert.Equal(12m, retry.TotalCost);
        Assert.Equal(16m, (await StockOfAsync(_ana, product)).QuantityOnHand);
    }

    [Fact]
    public async Task Misma_clave_con_otros_datos_responde_conflicto()
    {
        var product = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);
        var entrada = Entrada(warehouse.Id, (product.Id, 10m, 3m));
        await RegisterAsync(Andina, entrada);

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            RegisterAsync(Andina, entrada with { Lines = [new InventoryMovementLine(product.Id, 11m, 3m)] }));

        Assert.Equal("inventory_idempotency_conflict", error.Code);
        Assert.Equal(10m, (await StockOfAsync(_ana, product)).QuantityOnHand);
    }

    [Fact]
    public async Task Dos_reintentos_simultaneos_registran_un_solo_movimiento()
    {
        var product = await CreateProductAsync(_ana);
        var warehouse = await DefaultWarehouseAsync(_ana);
        var entrada = Entrada(warehouse.Id, (product.Id, 2m, 1m));

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => RegisterAsync(Andina, entrada)));

        Assert.Single(results.Select(r => r.MovementId).Distinct());
        Assert.Single(results, r => !r.AlreadyProcessed);
        Assert.Equal(2m, (await StockOfAsync(_ana, product)).QuantityOnHand);
    }

    // ── Validaciones de ACUERDO-01 ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Rechaza_lo_que_ACUERDO_01_no_permite()
    {
        var product = await CreateProductAsync(_ana);
        var service = await CreateProductAsync(_ana, kind: "Service");
        var warehouse = await DefaultWarehouseAsync(_ana);
        var ok = Entrada(warehouse.Id, (product.Id, 1m, 1m));

        Assert.Equal("inventory_product_not_tracked", await RejectedCodeAsync(Andina, Entrada(warehouse.Id, (service.Id, 1m, 1m))));
        Assert.Equal("inventory_product_not_available", await RejectedCodeAsync(Andina, Entrada(warehouse.Id, (Guid.NewGuid(), 1m, 1m))));
        Assert.Equal("inventory_unit_cost_required", await RejectedCodeAsync(Andina, ok with { Lines = [new(product.Id, 1m, null)] }));
        Assert.Equal("inventory_unit_cost_invalid", await RejectedCodeAsync(Andina, ok with { Lines = [new(product.Id, 1m, -1m)] }));
        Assert.Equal("inventory_quantity_invalid", await RejectedCodeAsync(Andina, ok with { Lines = [new(product.Id, 0.00001m, 1m)] }));
        Assert.Equal("inventory_duplicate_product", await RejectedCodeAsync(Andina, ok with { Lines = [new(product.Id, 1m, 1m), new(product.Id, 1m, 1m)] }));
        Assert.Equal("inventory_lines_invalid", await RejectedCodeAsync(Andina, ok with { Lines = [] }));
        Assert.Equal("inventory_unit_cost_not_allowed", await RejectedCodeAsync(Andina,
            Salida(warehouse.Id, (product.Id, 1m)) with { Lines = [new(product.Id, 1m, 3m)] }));
        Assert.Equal("inventory_movement_kind_not_supported", await RejectedCodeAsync(Andina, ok with { Kind = InventoryMovementKind.Ajuste }));
        Assert.Equal("inventory_source_invalid", await RejectedCodeAsync(Andina, ok with { IdempotencyKey = "otra-clave" }));
        Assert.Equal("inventory_source_invalid", await RejectedCodeAsync(Andina, ok with { SourceModule = "sales" }));
    }

    [Fact]
    public async Task Bodega_inexistente_inactiva_o_de_otra_empresa_se_rechaza()
    {
        var product = await CreateProductAsync(_ana);
        var ajena = await ReadAsync<WarehouseResponse>(
            await _bruno.PostAsJsonAsync("/api/v1/warehouses", new CreateWarehouseRequest(NewCode("W"), "Bodega Pacífico"), Ct), HttpStatusCode.Created);
        var inactiva = await ReadAsync<WarehouseResponse>(
            await _ana.PostAsJsonAsync("/api/v1/warehouses", new CreateWarehouseRequest(NewCode("W"), "Bodega cerrada"), Ct), HttpStatusCode.Created);
        await ReadAsync<WarehouseResponse>(await _ana.PatchAsJsonAsync($"/api/v1/warehouses/{inactiva.Id}/status", new ChangeStatusRequest(false), Ct));

        foreach (var warehouseId in new[] { Guid.NewGuid(), ajena.Id, inactiva.Id })
        {
            Assert.Equal("inventory_warehouse_not_available", await RejectedCodeAsync(Andina, Entrada(warehouseId, (product.Id, 1m, 1m))));
        }
    }

    [Fact]
    public async Task Existencias_por_bodega_son_independientes()
    {
        var product = await CreateProductAsync(_ana);
        var principal = await DefaultWarehouseAsync(_ana);
        var norte = await ReadAsync<WarehouseResponse>(
            await _ana.PostAsJsonAsync("/api/v1/warehouses", new CreateWarehouseRequest(NewCode("N"), "Bodega norte"), Ct), HttpStatusCode.Created);

        await RegisterAsync(Andina, Entrada(norte.Id, (product.Id, 3m, 2m)));

        Assert.Equal(0m, (await StockOfAsync(_ana, product, principal.Id)).QuantityOnHand);
        Assert.Equal(3m, (await StockOfAsync(_ana, product, norte.Id)).QuantityOnHand);
        Assert.Equal("inventory_insufficient_stock", await RejectedCodeAsync(Andina, Salida(principal.Id, (product.Id, 1m))));
    }

    // ── API de bodegas y permisos ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Cada_empresa_tiene_una_sola_bodega_principal_que_no_se_desactiva()
    {
        var first = await DefaultWarehouseAsync(_ana);
        var again = await DefaultWarehouseAsync(_ana);
        var pacifico = await DefaultWarehouseAsync(_bruno);

        var disable = await _ana.PatchAsJsonAsync($"/api/v1/warehouses/{first.Id}/status", new ChangeStatusRequest(false), Ct);

        Assert.Equal(first.Id, again.Id);
        Assert.NotEqual(first.Id, pacifico.Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, disable.StatusCode);
        Assert.Equal("inventory_default_warehouse_required", await ProblemCodeAsync(disable));
    }

    [Fact]
    public async Task Codigo_de_bodega_duplicado_responde_409_y_la_de_otra_empresa_no_se_ve()
    {
        var code = NewCode("D");
        var created = await ReadAsync<WarehouseResponse>(
            await _ana.PostAsJsonAsync("/api/v1/warehouses", new CreateWarehouseRequest(code, "Bodega uno"), Ct), HttpStatusCode.Created);

        var duplicate = await _ana.PostAsJsonAsync("/api/v1/warehouses", new CreateWarehouseRequest(code.ToLowerInvariant(), "Bodega dos"), Ct);
        var otherTenant = await _bruno.PutAsJsonAsync($"/api/v1/warehouses/{created.Id}", new RenameWarehouseRequest("Ajena"), Ct);
        var stockOther = await _bruno.GetAsync($"/api/v1/stock?warehouseId={created.Id}", Ct);

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("inventory_warehouse_code_duplicated", await ProblemCodeAsync(duplicate));
        Assert.Equal(HttpStatusCode.NotFound, otherTenant.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stockOther.StatusCode);
    }

    [Fact]
    public async Task Rol_de_consulta_ve_existencias_pero_no_administra_bodegas()
    {
        var carla = _api.ClientFor(DevelopmentSeeder.CarlaEmail, Pacifico);

        var stock = await carla.GetAsync("/api/v1/stock", Ct);
        var create = await carla.PostAsJsonAsync("/api/v1/warehouses", new CreateWarehouseRequest(NewCode("C"), "No permitida"), Ct);

        Assert.Equal(HttpStatusCode.OK, stock.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }

    [Fact]
    public async Task Cambio_de_estado_sin_IsActive_responde_400_en_lugar_de_desactivar()
    {
        var product = await CreateProductAsync(_ana);

        var response = await _ana.PatchAsync($"/api/v1/products/{product.Id}/status", JsonContent.Create(new { }), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await _ana.GetFromJsonAsync<ProductResponse>($"/api/v1/products/{product.Id}", Ct))!.IsActive);
    }

    // ── INV-05: Ficha avanzada, valorización y toma física por bodega ────────────────────────

    private async Task WithInventoryAccountsAsync(HttpClient client, Func<string, string, Task> action)
    {
        const string mapPath = "/api/v1/accounting/posting-accounts";
        var map = await client.GetFromJsonAsync<List<PostingAccountResponse>>(mapPath, Ct);
        var previous = Assert.Single(map!, m => m.Function == "Inventory").AccountCode;
        var inventoryCode = NewCode("INV");
        var offsetCode = NewCode("DIF");
        foreach (var code in new[] { inventoryCode, offsetCode })
        {
            using var account = await client.PostAsJsonAsync(
                "/api/v1/accounts",
                new SaveAccountRequest(code, "Cuenta " + code, "Asset", "Debit", null, true),
                Ct);
            account.EnsureSuccessStatusCode();
        }

        using var assigned = await client.PutAsJsonAsync($"{mapPath}/Inventory", new { accountCode = inventoryCode }, Ct);
        assigned.EnsureSuccessStatusCode();
        try
        {
            await action(inventoryCode, offsetCode);
        }
        finally
        {
            using var restored = previous is null
                ? await client.DeleteAsync($"{mapPath}/Inventory", Ct)
                : await client.PutAsJsonAsync($"{mapPath}/Inventory", new { accountCode = previous }, Ct);
            restored.EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task Existencias_buscan_por_nombre_codigo_y_codigo_de_barras_y_valorizan_por_bodega()
    {
        var unit = await ReadAsync<UnitResponse>(
            await _ana.PostAsJsonAsync("/api/v1/units", new SaveUnitRequest(NewCode("U"), "Unidad"), Ct), HttpStatusCode.Created);
        var category = await ReadAsync<CategoryResponse>(
            await _ana.PostAsJsonAsync("/api/v1/categories", new SaveCategoryRequest("Cat " + NewCode("C")), Ct), HttpStatusCode.Created);
        var sku = NewCode("BAR");
        var barcode = "786" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var uniqueName = "Resma papel " + NewCode("N");

        var product = await ReadAsync<ProductResponse>(
            await _ana.PostAsJsonAsync("/api/v1/products", new SaveProductRequest(
                sku, uniqueName, "Product", unit.Id, 6.50m, "Standard", category.Id, barcode.ToLowerInvariant(),
                "Resma A4 75g", 4.10m, true, 5m), Ct),
            HttpStatusCode.Created);

        var principal = await DefaultWarehouseAsync(_ana);
        var sur = await ReadAsync<WarehouseResponse>(
            await _ana.PostAsJsonAsync("/api/v1/warehouses", new CreateWarehouseRequest(NewCode("S"), "Bodega sur"), Ct),
            HttpStatusCode.Created);

        await RegisterAsync(Andina, Entrada(principal.Id, (product.Id, 10m, 4.00m)));
        await RegisterAsync(Andina, Entrada(sur.Id, (product.Id, 3m, 5.00m)));

        foreach (var term in new[] { sku, uniqueName[..14], barcode.ToLowerInvariant() })
        {
            var report = await ReadAsync<StockReportResponse>(
                await _ana.GetAsync($"/api/v1/stock?warehouseId={principal.Id}&search={Uri.EscapeDataString(term)}", Ct));
            var item = Assert.Single(report.Items.Items, i => i.ProductId == product.Id);
            Assert.Equal(barcode, item.Barcode);
            Assert.Equal(10m, item.QuantityOnHand);
            Assert.Equal(4m, item.AverageCost);
            Assert.Equal(40m, item.TotalValue);
            Assert.False(item.BelowMinimum);
        }

        var surReport = await ReadAsync<StockReportResponse>(
            await _ana.GetAsync($"/api/v1/stock?warehouseId={sur.Id}&search={barcode}", Ct));
        var surItem = Assert.Single(surReport.Items.Items);
        Assert.Equal(3m, surItem.QuantityOnHand);
        Assert.Equal(5m, surItem.AverageCost);
        Assert.Equal(15m, surItem.TotalValue);
        Assert.Equal(15m, surReport.TotalValue);
        Assert.True(surItem.BelowMinimum);
    }

    [Fact]
    public async Task Conteo_fisico_con_diferencia_positiva_y_negativa_vincula_ajuste_kardex_y_asiento()
    {
        await WithInventoryAccountsAsync(_ana, async (inventoryCode, offsetCode) =>
        {
            // Período exclusivo: Ventas usa y cierra mayo de 2089 en esta misma base compartida.
            var date = new DateOnly(2089, 7, 15);
            await ReadAsync<AccountingPeriodResponse>(
                await _ana.PostAsJsonAsync("/api/v1/accounting/periods", new { year = date.Year, month = date.Month }, Ct),
                HttpStatusCode.Created);

            var product = await CreateProductAsync(_ana);
            var warehouse = await DefaultWarehouseAsync(_ana);
            await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 10m, 3m)));

            // 1) Diferencia positiva (+4): registrado 10, contado 14, aplicado a USD 4.00 -> +16.00 USD
            var surplusId = Guid.CreateVersion7();
            var surplusPending = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts",
                    new RegisterPhysicalCountRequest(surplusId, warehouse.Id, product.Id, 14m), Ct));

            Assert.Equal(10m, surplusPending.Recorded);
            Assert.Equal(14m, surplusPending.Counted);
            Assert.Equal(4m, surplusPending.Difference);
            Assert.Equal(3m, surplusPending.UnitCost);
            Assert.Null(surplusPending.AppliedAt);
            Assert.Null(surplusPending.AdjustmentId);
            Assert.Equal(10m, (await StockOfAsync(_ana, product, warehouse.Id)).QuantityOnHand);

            var pendingList = await ReadAsync<PagedResult<PhysicalCountResponse>>(
                await _ana.GetAsync($"/api/v1/stock/physical-counts?warehouseId={warehouse.Id}&productId={product.Id}&pending=true", Ct));
            Assert.Equal(surplusId, Assert.Single(pendingList.Items).Id);

            var surplusApplied = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync($"/api/v1/stock/physical-counts/{surplusId}/apply",
                    new ApplyPhysicalCountRequest(date, offsetCode, 4m), Ct));

            Assert.NotNull(surplusApplied.AppliedAt);
            Assert.Equal(3m, surplusApplied.UnitCost);
            Assert.Equal(4m, surplusApplied.AppliedUnitCost);
            Assert.Equal(16m, surplusApplied.AdjustmentCost);
            Assert.NotNull(surplusApplied.AdjustmentId);
            Assert.NotNull(surplusApplied.MovementId);
            Assert.NotNull(surplusApplied.JournalEntryId);

            var stockAfterSurplus = await StockOfAsync(_ana, product, warehouse.Id);
            Assert.Equal(14m, stockAfterSurplus.QuantityOnHand);
            Assert.Equal(3.2857m, stockAfterSurplus.AverageCost);

            var surplusJournal = await ReadAsync<JournalEntryResponse>(
                await _ana.GetAsync($"/api/v1/journal-entries/{surplusApplied.JournalEntryId}", Ct));
            Assert.Equal(surplusApplied.AdjustmentId, surplusJournal.SourceDocumentId);
            Assert.Contains(surplusId.ToString("D"), surplusJournal.Description, StringComparison.Ordinal);
            Assert.Equal(16m, Assert.Single(surplusJournal.Lines, l => l.AccountCode == inventoryCode).Debit);
            Assert.Equal(16m, Assert.Single(surplusJournal.Lines, l => l.AccountCode == offsetCode).Credit);

            // 2) Diferencia negativa (-5): registrado 14, contado 9, salida al promedio vigente (3.2857 * 5 = 16.43 USD)
            var shortageId = Guid.CreateVersion7();
            var shortagePending = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts",
                    new RegisterPhysicalCountRequest(shortageId, warehouse.Id, product.Id, 9m), Ct));

            Assert.Equal(14m, shortagePending.Recorded);
            Assert.Equal(-5m, shortagePending.Difference);

            using var withCustomCostOnShortage = await _ana.PostAsJsonAsync(
                $"/api/v1/stock/physical-counts/{shortageId}/apply",
                new ApplyPhysicalCountRequest(date, offsetCode, 2m),
                Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, withCustomCostOnShortage.StatusCode);
            Assert.Equal("inventory_unit_cost_not_allowed", await ProblemCodeAsync(withCustomCostOnShortage));

            var shortageApplied = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync($"/api/v1/stock/physical-counts/{shortageId}/apply",
                    new ApplyPhysicalCountRequest(date, offsetCode, null), Ct));

            Assert.Equal(16.43m, shortageApplied.AdjustmentCost);
            Assert.Equal(3.2857m, shortageApplied.UnitCost);
            Assert.Equal(3.2857m, shortageApplied.AppliedUnitCost);

            var stockAfterShortage = await StockOfAsync(_ana, product, warehouse.Id);
            Assert.Equal(9m, stockAfterShortage.QuantityOnHand);
            Assert.Equal(3.2857m, stockAfterShortage.AverageCost);
            Assert.Equal(29.57m, stockAfterShortage.TotalValue);

            var shortageJournal = await ReadAsync<JournalEntryResponse>(
                await _ana.GetAsync($"/api/v1/journal-entries/{shortageApplied.JournalEntryId}", Ct));
            Assert.Equal(shortageApplied.AdjustmentId, shortageJournal.SourceDocumentId);
            Assert.Equal(16.43m, Assert.Single(shortageJournal.Lines, l => l.AccountCode == offsetCode).Debit);
            Assert.Equal(16.43m, Assert.Single(shortageJournal.Lines, l => l.AccountCode == inventoryCode).Credit);

            var kardex = await ReadAsync<KardexResponse>(
                await _ana.GetAsync($"/api/v1/products/{product.Id}/kardex?warehouseId={warehouse.Id}", Ct));
            Assert.Equal(3, kardex.Entries.TotalCount);
            var focusedKardex = await ReadAsync<KardexResponse>(
                await _ana.GetAsync($"/api/v1/products/{product.Id}/kardex?warehouseId={warehouse.Id}&pageSize=1&movementId={surplusApplied.MovementId}", Ct));
            Assert.Equal(2, focusedKardex.Entries.Page);
            Assert.Equal(3, focusedKardex.Entries.TotalCount);
            Assert.Equal(surplusApplied.MovementId, Assert.Single(focusedKardex.Entries.Items).MovementId);
            var surplusKardex = Assert.Single(kardex.Entries.Items, e => e.MovementId == surplusApplied.MovementId);
            var shortageKardex = Assert.Single(kardex.Entries.Items, e => e.MovementId == shortageApplied.MovementId);
            Assert.Equal(("adjustment", surplusApplied.AdjustmentId!.Value, 4m, 0m, 16m, 14m),
                (surplusKardex.SourceDocumentType, surplusKardex.SourceDocumentId, surplusKardex.QuantityIn, surplusKardex.QuantityOut, surplusKardex.LineCost, surplusKardex.QuantityAfter!.Value));
            Assert.Equal(("adjustment", shortageApplied.AdjustmentId!.Value, 0m, 5m, 16.43m, 9m),
                (shortageKardex.SourceDocumentType, shortageKardex.SourceDocumentId, shortageKardex.QuantityIn, shortageKardex.QuantityOut, shortageKardex.LineCost, shortageKardex.QuantityAfter!.Value));
        });
    }

    [Fact]
    public async Task Conteo_fisico_sin_diferencia_reintentos_conteo_desactualizado_y_periodo_cerrado()
    {
        await WithInventoryAccountsAsync(_ana, async (_, offsetCode) =>
        {
            var date = new DateOnly(2089, 6, 10);
            var period = await ReadAsync<AccountingPeriodResponse>(
                await _ana.PostAsJsonAsync("/api/v1/accounting/periods", new { year = date.Year, month = date.Month }, Ct),
                HttpStatusCode.Created);

            var product = await CreateProductAsync(_ana);
            var warehouse = await DefaultWarehouseAsync(_ana);
            await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 6m, 3m)));

            // 1) Sin diferencias: se confirma sin ajuste ni asiento y reintenta idempotente.
            var exactRequest = new RegisterPhysicalCountRequest(Guid.CreateVersion7(), warehouse.Id, product.Id, 6m);
            var exact = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts", exactRequest, Ct));
            var exactRetry = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts", exactRequest, Ct));
            Assert.Equal(exact.Id, exactRetry.Id);

            using var idConflict = await _ana.PostAsJsonAsync(
                "/api/v1/stock/physical-counts",
                exactRequest with { Counted = 7m },
                Ct);
            Assert.Equal(HttpStatusCode.Conflict, idConflict.StatusCode);
            Assert.Equal("physical_count_id_conflict", await ProblemCodeAsync(idConflict));

            var exactApplied = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync($"/api/v1/stock/physical-counts/{exact.Id}/apply", new ApplyPhysicalCountRequest(null, null, null), Ct));
            Assert.NotNull(exactApplied.AppliedAt);
            Assert.Equal(0m, exactApplied.AdjustmentCost);
            Assert.Null(exactApplied.AdjustmentId);
            Assert.Null(exactApplied.MovementId);
            Assert.Null(exactApplied.JournalEntryId);

            // 2) Conteo desactualizado (stale): ocurre un movimiento antes de aplicar -> 409 physical_count_stale.
            var staleCount = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts",
                    new RegisterPhysicalCountRequest(Guid.CreateVersion7(), warehouse.Id, product.Id, 5m), Ct));
            await RegisterAsync(Andina, Entrada(warehouse.Id, (product.Id, 2m, 3m)));

            using var staleApply = await _ana.PostAsJsonAsync(
                $"/api/v1/stock/physical-counts/{staleCount.Id}/apply",
                new ApplyPhysicalCountRequest(date, offsetCode, null),
                Ct);
            Assert.Equal(HttpStatusCode.Conflict, staleApply.StatusCode);
            Assert.Equal("physical_count_stale", await ProblemCodeAsync(staleApply));
            Assert.Equal(8m, (await StockOfAsync(_ana, product, warehouse.Id)).QuantityOnHand);

            // 3) Período no abierto revierte todo; tras aplicar y cerrar, reintento devuelve el mismo resultado.
            var validCount = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts",
                    new RegisterPhysicalCountRequest(Guid.CreateVersion7(), warehouse.Id, product.Id, 7m), Ct));

            using var missingPeriod = await _ana.PostAsJsonAsync(
                $"/api/v1/stock/physical-counts/{validCount.Id}/apply",
                new ApplyPhysicalCountRequest(new DateOnly(2096, 1, 15), offsetCode, null),
                Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, missingPeriod.StatusCode);
            Assert.Equal("period_not_found", await ProblemCodeAsync(missingPeriod));
            Assert.Null((await ReadAsync<PhysicalCountResponse>(
                await _ana.GetAsync($"/api/v1/stock/physical-counts/{validCount.Id}", Ct))).AppliedAt);
            Assert.Equal(8m, (await StockOfAsync(_ana, product, warehouse.Id)).QuantityOnHand);

            var applied = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync($"/api/v1/stock/physical-counts/{validCount.Id}/apply",
                    new ApplyPhysicalCountRequest(date, offsetCode, null), Ct));
            using var closed = await _ana.PostAsJsonAsync(
                $"/api/v1/accounting/periods/{period.Id}/close",
                new { reason = "Cierre tras toma física" },
                Ct);
            closed.EnsureSuccessStatusCode();

            var retryAfterClose = await ReadAsync<PhysicalCountResponse>(
                await _ana.PostAsJsonAsync($"/api/v1/stock/physical-counts/{validCount.Id}/apply",
                    new ApplyPhysicalCountRequest(date, offsetCode, null), Ct));
            Assert.Equal(applied.MovementId, retryAfterClose.MovementId);
            Assert.Equal(applied.JournalEntryId, retryAfterClose.JournalEntryId);
            Assert.Equal(7m, (await StockOfAsync(_ana, product, warehouse.Id)).QuantityOnHand);
        });
    }

    [Fact]
    public async Task Conteo_fisico_respeta_permisos_reglas_de_ficha_y_aislamiento_entre_empresas()
    {
        var anaWarehouse = await DefaultWarehouseAsync(_ana);
        var anaProduct = await CreateProductAsync(_ana);
        var anaService = await CreateProductAsync(_ana, kind: "Service");
        var anaCount = await ReadAsync<PhysicalCountResponse>(
            await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts",
                new RegisterPhysicalCountRequest(Guid.CreateVersion7(), anaWarehouse.Id, anaProduct.Id, 3m), Ct));

        // Validaciones de cantidad y ficha (servicio no controla inventario).
        using var negative = await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts",
            new RegisterPhysicalCountRequest(Guid.CreateVersion7(), anaWarehouse.Id, anaProduct.Id, -1m), Ct);
        using var serviceCount = await _ana.PostAsJsonAsync("/api/v1/stock/physical-counts",
            new RegisterPhysicalCountRequest(Guid.CreateVersion7(), anaWarehouse.Id, anaService.Id, 1m), Ct);
        Assert.Equal("physical_count_invalid", await ProblemCodeAsync(negative));
        Assert.Equal("inventory_product_not_tracked", await ProblemCodeAsync(serviceCount));

        // Aislamiento entre empresas: Bruno (Pacífico) no ve ni altera conteos, bodegas ni productos de Andina.
        var brunoWarehouse = await DefaultWarehouseAsync(_bruno);
        var brunoProduct = await CreateProductAsync(_bruno);

        using var foreignList = await _bruno.GetAsync($"/api/v1/stock/physical-counts?warehouseId={anaWarehouse.Id}", Ct);
        using var foreignGet = await _bruno.GetAsync($"/api/v1/stock/physical-counts/{anaCount.Id}", Ct);
        using var foreignApply = await _bruno.PostAsJsonAsync(
            $"/api/v1/stock/physical-counts/{anaCount.Id}/apply",
            new ApplyPhysicalCountRequest(Today, "5.01", 1m),
            Ct);
        using var foreignWarehouseRegister = await _bruno.PostAsJsonAsync("/api/v1/stock/physical-counts",
            new RegisterPhysicalCountRequest(Guid.CreateVersion7(), anaWarehouse.Id, brunoProduct.Id, 2m), Ct);
        using var foreignProductRegister = await _bruno.PostAsJsonAsync("/api/v1/stock/physical-counts",
            new RegisterPhysicalCountRequest(Guid.CreateVersion7(), brunoWarehouse.Id, anaProduct.Id, 2m), Ct);

        Assert.Equal(HttpStatusCode.NotFound, foreignList.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignGet.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignApply.StatusCode);
        Assert.Equal("inventory_warehouse_not_available", await ProblemCodeAsync(foreignWarehouseRegister));
        Assert.Equal("inventory_product_not_available", await ProblemCodeAsync(foreignProductRegister));

        // Permisos: Carla (Consulta en Pacífico) puede consultar conteos, pero no registrarlos ni aplicarlos.
        var brunoCount = await ReadAsync<PhysicalCountResponse>(
            await _bruno.PostAsJsonAsync("/api/v1/stock/physical-counts",
                new RegisterPhysicalCountRequest(Guid.CreateVersion7(), brunoWarehouse.Id, brunoProduct.Id, 0m), Ct));
        var carla = _api.ClientFor(DevelopmentSeeder.CarlaEmail, Pacifico);

        using var carlaList = await carla.GetAsync($"/api/v1/stock/physical-counts?warehouseId={brunoWarehouse.Id}", Ct);
        using var carlaGet = await carla.GetAsync($"/api/v1/stock/physical-counts/{brunoCount.Id}", Ct);
        using var carlaRegister = await carla.PostAsJsonAsync("/api/v1/stock/physical-counts",
            new RegisterPhysicalCountRequest(Guid.CreateVersion7(), brunoWarehouse.Id, brunoProduct.Id, 1m), Ct);
        using var carlaApply = await carla.PostAsJsonAsync(
            $"/api/v1/stock/physical-counts/{brunoCount.Id}/apply",
            new ApplyPhysicalCountRequest(null, null, null),
            Ct);

        Assert.Equal(HttpStatusCode.OK, carlaList.StatusCode);
        Assert.Equal(HttpStatusCode.OK, carlaGet.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, carlaRegister.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, carlaApply.StatusCode);

        var stillPending = await ReadAsync<PhysicalCountResponse>(
            await _ana.GetAsync($"/api/v1/stock/physical-counts/{anaCount.Id}", Ct));
        Assert.Null(stillPending.AppliedAt);
    }
}
