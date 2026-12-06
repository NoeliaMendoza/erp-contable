using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.Api.Security;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Paging;
using ERP.DbMigrator;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Inventory.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class ProductionApiTests(PostgresFixture database) : IAsyncLifetime
{
    private const string Url = "/api/v1/production";
    private const int Year = 2084;
    private ErpApiFactory _api = null!;
    private HttpClient _ana = null!;
    private HttpClient _bruno = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed record Scenario(ProductionRecipeResponse Recipe, SaveProductionRecipeRequest Definition,
        ProductResponse Material, ProductResponse Finished, WarehouseResponse Warehouse, AccountResponse Overhead, int Month);

    public async ValueTask InitializeAsync()
    {
        _api = new ErpApiFactory(database);
        _ana = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        _bruno = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, Year, Ct);
    }
    public async ValueTask DisposeAsync() { _ana.Dispose(); _bruno.Dispose(); await _api.DisposeAsync(); }
    private static string Code() => "PRO" + Guid.NewGuid().ToString("N")[..7].ToUpperInvariant();
    private static async Task<T> Read<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using (response)
        { Assert.True(response.StatusCode == expected, await response.Content.ReadAsStringAsync(Ct)); return (await response.Content.ReadFromJsonAsync<T>(Ct))!; }
    }
    private static async Task AssertCode(HttpResponseMessage response, string code, HttpStatusCode expected = HttpStatusCode.UnprocessableEntity)
    {
        using (response)
        {
            Assert.Equal(expected, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
        }
    }
    private async Task<ProductResponse> Product(HttpClient? client = null, string kind = "Product")
    {
        client ??= _ana;
        var unit = await Read<UnitResponse>(await client.PostAsJsonAsync("/api/v1/units", new SaveUnitRequest(Code(), "Unidad"), Ct), HttpStatusCode.Created);
        return await Read<ProductResponse>(await client.PostAsJsonAsync("/api/v1/products", new SaveProductRequest(Code(), "Producto " + kind, kind, unit.Id, 5m, "ZeroRated"), Ct), HttpStatusCode.Created);
    }
    private async Task<AccountResponse> Account(string kind, HttpClient client) => await Read<AccountResponse>(await client.PostAsJsonAsync("/api/v1/accounts",
        new SaveAccountRequest(Code(), "Cuenta de producción", kind, "Debit", null, true), Ct), HttpStatusCode.Created);
    private async Task SeedStock(Guid productId, Guid warehouseId, decimal quantity, decimal cost, Guid? tenant = null)
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(tenant ?? DevelopmentSeeder.TenantAndinaId, []);
        var id = Guid.CreateVersion7();
        await scope.ServiceProvider.GetRequiredService<IInventoryMovementService>().RegisterAsync(new InventoryMovementRequest($"purchases:receipt:{id:D}",
            "purchases", "receipt", id, warehouseId, InventoryMovementKind.Entrada, new DateOnly(Year, 1, 1), [new(productId, quantity, cost)]), Ct);
    }
    private async Task<Scenario> Setup(decimal stock = 100m, decimal overhead = 10m, decimal waste = 20m, int month = 5,
        HttpClient? client = null, Guid? tenant = null)
    {
        client ??= _ana;
        var material = await Product(client); var finished = await Product(client);
        var warehouse = (await client.GetFromJsonAsync<List<WarehouseResponse>>("/api/v1/warehouses", Ct))!.Single(w => w.IsDefault);
        var raw = await Account("Asset", client); var fg = await Account("Asset", client); var expense = await Account("Expense", client);
        var definition = new SaveProductionRecipeRequest(Guid.CreateVersion7(), Code(), "Receta de prueba", finished.Id,
            10m, waste, overhead, new(raw.Code, fg.Code, expense.Code), [new(material.Id, 20m)]);
        var recipe = await Read<ProductionRecipeResponse>(await client.PostAsJsonAsync(Url + "/recipes", definition, Ct), HttpStatusCode.Created);
        if (stock > 0m) { await SeedStock(material.Id, warehouse.Id, stock, 2m, tenant); }
        return new(recipe, definition, material, finished, warehouse, expense, month);
    }
    private async Task<ProductionOrderResponse> Order(Scenario s, decimal quantity = 10m) =>
        await Read<ProductionOrderResponse>(await _ana.PostAsJsonAsync(Url + "/orders", new CreateProductionOrderRequest(Guid.CreateVersion7(),
            s.Recipe.Id, s.Warehouse.Id, new DateOnly(Year, s.Month, 10), quantity), Ct), HttpStatusCode.Created);
    private static CompleteProductionOrderRequest Completion(Scenario s, decimal input = 26m, decimal output = 8m, decimal overhead = 12m) =>
        new(Guid.CreateVersion7(), new DateOnly(Year, s.Month, 12), output, overhead, [new(s.Material.Id, input)]);
    private async Task<ProductionOrderResponse> Complete(ProductionOrderResponse order, CompleteProductionOrderRequest body, HttpClient? client = null) =>
        await Read<ProductionOrderResponse>(await (client ?? _ana).PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/complete", body, Ct));
    private async Task<(decimal Quantity, decimal Average)> Balance(Scenario s, Guid productId)
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        return await db.InTenantTransactionAsync(async ct =>
        {
            var value = await db.StockBalances.AsNoTracking().SingleOrDefaultAsync(b => b.ProductId == productId && b.WarehouseId == s.Warehouse.Id, ct);
            return (value?.QuantityOnHand ?? 0m, value?.AverageCost ?? 0m);
        }, Ct);
    }
    private async Task AssertNoEffects(Scenario s, ProductionOrderResponse order)
    {
        Assert.Equal(0m, (await Balance(s, s.Finished.Id)).Quantity);
        var detail = await _ana.GetFromJsonAsync<ProductionOrderResponse>(Url + $"/orders/{order.Order.Id}", Ct);
        Assert.Equal("Draft", detail!.Order.Status); Assert.Null(detail.JournalEntryId);
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var movements = await db.InTenantTransactionAsync(ct => db.InventoryMovements.CountAsync(m => m.SourceModule == "production" && m.SourceDocumentId == order.Order.Id, ct), Ct);
        Assert.Equal(0, movements);
    }
    private async Task ClosePeriod(int month)
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var period = await scope.ServiceProvider.GetRequiredService<IAccountingPeriodService>().FindByDateAsync(new DateOnly(Year, month, 1), Ct);
        using var closed = await _ana.PostAsJsonAsync($"/api/v1/accounting/periods/{period!.Id}/close", new { reason = "Prueba de cierre" }, Ct);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
    }

    [Fact]
    public async Task Cierre_con_consumo_real_y_merma_cuadra_costos_kardex_asiento_y_disponibilidad()
    {
        var s = await Setup(); var order = await Order(s);
        Assert.Equal(25m, Assert.Single(order.Materials).ExpectedQuantity);
        Assert.Equal(100m, order.Materials[0].Available); Assert.Equal(0m, order.Materials[0].Missing);
        Assert.Equal(60m, order.Order.ExpectedCost);
        var result = await Complete(order, Completion(s));
        Assert.Equal("Completed", result.Order.Status); Assert.Equal(64m, result.Order.TotalCost);
        Assert.Equal(52m, result.MaterialCost); Assert.Equal(12m, result.OverheadCost); Assert.Equal(8m, result.UnitCost);
        Assert.Equal(4m, result.CostVariance); Assert.Equal(-2m, result.OutputVariance);
        Assert.Equal(1m, Assert.Single(result.Materials).QuantityVariance); Assert.Equal(10m, result.Materials[0].ActualLossQuantity);
        Assert.Null(result.Materials[0].Available);
        Assert.Equal(74m, (await Balance(s, s.Material.Id)).Quantity);
        Assert.Equal((8m, 8m), await Balance(s, s.Finished.Id));
        var journal = await _ana.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{result.JournalEntryId}", Ct);
        Assert.Equal(64m, journal!.TotalDebit); Assert.Equal(journal.TotalDebit, journal.TotalCredit);
        Assert.Equal("production", journal.SourceModule); Assert.Equal(order.Order.Id, journal.SourceDocumentId);
        Assert.Equal(52m, Assert.Single(journal.Lines, l => l.AccountCode == s.Definition.Accounts.Materials).Credit);
        var kardex = await _ana.GetFromJsonAsync<KardexResponse>($"/api/v1/products/{s.Finished.Id}/kardex?warehouseId={s.Warehouse.Id}&movementId={result.ReceiptMovementId}", Ct);
        var row = Assert.Single(kardex!.Entries.Items, l => l.MovementId == result.ReceiptMovementId); Assert.Equal(64m, row.LineCost); Assert.Equal(order.Order.Id, row.SourceDocumentId);
        var list = await _ana.GetFromJsonAsync<PagedResult<ProductionOrderSummary>>(Url + $"/orders?status=Completed&from={Year}-05-01&to={Year}-05-31&pageSize=100", Ct);
        Assert.Contains(list!.Items, o => o.Id == order.Order.Id);
        var options = await _ana.GetFromJsonAsync<ProductionOptionsResponse>(Url + "/options", Ct);
        Assert.Contains(options!.Accounts, a => a.Code == s.Definition.Accounts.FinishedGoods && a.Kind == "Asset");
        Assert.Contains(options.Products, p => p.Id == s.Material.Id);
    }

    [Fact]
    public async Task Versionar_no_cambia_la_orden_previa_y_reintentos_conservan_definicion()
    {
        var s = await Setup(); var order = await Order(s);
        var retry = await Read<ProductionRecipeResponse>(await _ana.PostAsJsonAsync(Url + "/recipes", s.Definition, Ct));
        Assert.True(retry.AlreadyProcessed);
        var next = s.Definition with { Id = Guid.CreateVersion7(), Name = "Segunda versión", Yield = 20m };
        var v2 = await Read<ProductionRecipeResponse>(await _ana.PostAsJsonAsync(Url + $"/recipes/{s.Recipe.Id}/versions", next, Ct), HttpStatusCode.Created);
        Assert.Equal(2, v2.Version); Assert.Equal(s.Recipe.FamilyId, v2.FamilyId); Assert.Equal(s.Recipe.Id, v2.PreviousVersionId);
        var old = await _ana.GetFromJsonAsync<ProductionRecipeResponse>(Url + $"/recipes/{s.Recipe.Id}", Ct);
        Assert.False(old!.IsActive); Assert.Equal(10m, old.Yield);
        await AssertCode(await _ana.PostAsJsonAsync(Url + "/orders", new CreateProductionOrderRequest(Guid.NewGuid(), old.Id,
            s.Warehouse.Id, new DateOnly(Year, 5, 10), 10m), Ct), "production_recipe_inactive");
        var done = await Complete(order, Completion(s)); Assert.Equal(1, done.Order.RecipeVersion);
        await AssertCode(await _ana.PatchAsJsonAsync(Url + $"/recipes/{old.Id}/status", new { isActive = true }, Ct),
            "production_recipe_active_version_exists", HttpStatusCode.Conflict);
        var listed = await _ana.GetFromJsonAsync<PagedResult<ProductionRecipeResponse>>(Url + $"/recipes?familyId={old.FamilyId}&search={old.Code.ToLowerInvariant()}&pageSize=1", Ct);
        Assert.Equal(2, listed!.TotalCount); Assert.Single(listed.Items);
        using var deactivate = await _ana.PatchAsJsonAsync(Url + $"/recipes/{v2.Id}/status", new { isActive = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        using var reactivate = await _ana.PatchAsJsonAsync(Url + $"/recipes/{old.Id}/status", new { isActive = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, reactivate.StatusCode);
        await AssertCode(await _ana.PostAsJsonAsync(Url + "/recipes", s.Definition with { Id = Guid.NewGuid() }, Ct), "production_recipe_code_exists", HttpStatusCode.Conflict);
        await AssertCode(await _ana.PostAsJsonAsync(Url + "/recipes", s.Definition with { Name = "Cambiar anterior" }, Ct), "production_recipe_id_conflict", HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Stock_insuficiente_y_cuenta_desactivada_rechazan_sin_efectos()
    {
        var scarce = await Setup(stock: 2m); var a = await Order(scarce);
        Assert.Equal(23m, a.Materials[0].Missing);
        await AssertCode(await _ana.PostAsJsonAsync(Url + $"/orders/{a.Order.Id}/complete", Completion(scarce), Ct), "inventory_insufficient_stock");
        await AssertNoEffects(scarce, a); Assert.Equal(2m, (await Balance(scarce, scarce.Material.Id)).Quantity);
        var s = await Setup(); var b = await Order(s);
        using var inactive = await _ana.PatchAsJsonAsync($"/api/v1/accounts/{s.Overhead.Id}/status", new { isActive = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, inactive.StatusCode);
        await AssertCode(await _ana.PostAsJsonAsync(Url + $"/orders/{b.Order.Id}/complete", Completion(s), Ct), "production_account_not_configured");
        await AssertNoEffects(s, b); Assert.Equal(100m, (await Balance(s, s.Material.Id)).Quantity);
    }

    [Fact]
    public async Task Periodo_cerrado_bloquea_cierre_y_reintento_identico_se_resuelve_antes_de_validarlo()
    {
        var s = await Setup(month: 11); var order = await Order(s); var body = Completion(s);
        var first = await Complete(order, body);
        await ClosePeriod(11);
        var retry = await Complete(order, body with { Quantity = 8.00m, OverheadCost = 12.00m, Materials = [new(s.Material.Id, 26.0000m)] });
        Assert.True(retry.AlreadyProcessed); Assert.Equal(first.JournalEntryId, retry.JournalEntryId);
        await AssertCode(await _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/complete", body with { OverheadCost = 13m }, Ct), "production_completion_conflict", HttpStatusCode.Conflict);
        var closed = await Setup(month: 12); var other = await Order(closed); await ClosePeriod(12);
        await AssertCode(await _ana.PostAsJsonAsync(Url + $"/orders/{other.Order.Id}/complete", Completion(closed), Ct), "period_closed");
        await AssertNoEffects(closed, other);
    }

    [Fact]
    public async Task Fallo_contable_despues_de_mover_stock_revierte_orden_y_ambos_movimientos()
    {
        var s = await Setup(); var order = await Order(s); var body = Completion(s);
        await using var failing = _api.WithWebHostBuilder(b => b.ConfigureServices(services => services.AddScoped<IProductionAccountingService>(sp =>
            new RejectPosting(new ProductionAccountingService(sp.GetRequiredService<AccountingDbContext>(),
                sp.GetRequiredService<SharedTenantTransactionContext>(), sp.GetRequiredService<IAccountingPostingService>())))));
        using var client = failing.CreateClient();
        client.DefaultRequestHeaders.Add(AuthenticationSetup.DevelopmentUserHeader, DevelopmentSeeder.AnaEmail);
        client.DefaultRequestHeaders.Add(TenantResolutionMiddleware.TenantHeader, DevelopmentSeeder.TenantAndinaId.ToString());
        await AssertCode(await client.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/complete", body, Ct), "production_test_rejection");
        Assert.Equal(100m, (await Balance(s, s.Material.Id)).Quantity); await AssertNoEffects(s, order);
        Assert.Equal("Completed", (await Complete(order, body)).Order.Status);
    }

    [Fact]
    public async Task Anulacion_restituye_costos_historicos_y_reintenta_tras_cerrar_sin_duplicar()
    {
        var s = await Setup(month: 10); var order = await Order(s); var done = await Complete(order, Completion(s));
        await SeedStock(s.Finished.Id, s.Warehouse.Id, 2m, 12m);
        var body = new CancelProductionOrderRequest(Guid.CreateVersion7(), new DateOnly(Year, 10, 13), " Error de orden ");
        var cancelled = await Read<ProductionOrderResponse>(await _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/cancel", body, Ct));
        Assert.Equal("Cancelled", cancelled.Order.Status); Assert.Equal(64m, cancelled.Order.TotalCost);
        Assert.Equal((2m, 12m), await Balance(s, s.Finished.Id)); Assert.Equal(100m, (await Balance(s, s.Material.Id)).Quantity);
        Assert.Equal(done.JournalEntryId, cancelled.JournalEntryId); Assert.NotNull(cancelled.ReversalJournalEntryId);
        var inverse = await _ana.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{cancelled.ReversalJournalEntryId}", Ct);
        Assert.Equal(64m, inverse!.TotalDebit); Assert.Equal(64m, inverse.TotalCredit);
        var kardex = await _ana.GetFromJsonAsync<KardexResponse>($"/api/v1/products/{s.Finished.Id}/kardex?warehouseId={s.Warehouse.Id}&movementId={cancelled.ReceiptReturnId}", Ct);
        Assert.Equal(64m, Assert.Single(kardex!.Entries.Items, l => l.MovementId == cancelled.ReceiptReturnId).LineCost);
        await ClosePeriod(10);
        var retry = await Read<ProductionOrderResponse>(await _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/cancel", body, Ct));
        Assert.True(retry.AlreadyProcessed); Assert.Equal(cancelled.ReceiptReturnId, retry.ReceiptReturnId);
        await AssertCode(await _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/cancel", body with { Reason = "Otro motivo" }, Ct), "production_cancellation_conflict", HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Sin_terminados_suficientes_la_anulacion_no_restituye_materiales_ni_revierte_asiento()
    {
        var s = await Setup(); var order = await Order(s); await Complete(order, Completion(s));
        using (var scope = _api.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
            var id = Guid.CreateVersion7();
            await scope.ServiceProvider.GetRequiredService<IInventoryMovementService>().RegisterAsync(new InventoryMovementRequest($"sales:invoice:{id:D}",
                "sales", "invoice", id, s.Warehouse.Id, InventoryMovementKind.Salida, new DateOnly(Year, 5, 13), [new(s.Finished.Id, 5m, null)]), Ct);
        }
        await AssertCode(await _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/cancel", new CancelProductionOrderRequest(Guid.NewGuid(), new DateOnly(Year, 5, 14), "Corregir"), Ct), "inventory_insufficient_stock");
        Assert.Equal(74m, (await Balance(s, s.Material.Id)).Quantity); Assert.Equal(3m, (await Balance(s, s.Finished.Id)).Quantity);
        var still = await _ana.GetFromJsonAsync<ProductionOrderResponse>(Url + $"/orders/{order.Order.Id}", Ct);
        Assert.Equal("Completed", still!.Order.Status); Assert.Null(still.ReversalJournalEntryId);
    }

    [Fact]
    public async Task Cierres_concurrentes_no_duplican_orden_y_dos_ordenes_no_consumen_el_mismo_stock()
    {
        var s = await Setup(stock: 100m); var order = await Order(s); var body = Completion(s);
        var responses = await Task.WhenAll(_ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/complete", body, Ct), _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/complete", body, Ct));
        var a = await Read<ProductionOrderResponse>(responses[0]); var b = await Read<ProductionOrderResponse>(responses[1]);
        Assert.Equal(a.JournalEntryId, b.JournalEntryId); Assert.NotEqual(a.AlreadyProcessed, b.AlreadyProcessed);
        Assert.Equal(74m, (await Balance(s, s.Material.Id)).Quantity);
        var scarce = await Setup(stock: 10m, waste: 0m); var one = await Order(scarce, 1m); var two = await Order(scarce, 1m);
        var pair = await Task.WhenAll(_ana.PostAsJsonAsync(Url + $"/orders/{one.Order.Id}/complete", Completion(scarce, 6m, 1m, 1m), Ct),
            _ana.PostAsJsonAsync(Url + $"/orders/{two.Order.Id}/complete", Completion(scarce, 6m, 1m, 1m), Ct));
        Assert.Single(pair, r => r.StatusCode == HttpStatusCode.OK); Assert.Single(pair, r => r.StatusCode == HttpStatusCode.UnprocessableEntity);
        foreach (var response in pair) { response.Dispose(); }
        Assert.Equal(4m, (await Balance(scarce, scarce.Material.Id)).Quantity);
        Assert.Equal(1m, (await Balance(scarce, scarce.Finished.Id)).Quantity);
    }

    [Fact]
    public async Task Aislamiento_permisos_y_campos_obligatorios_impiden_operaciones_incompletas()
    {
        var s = await Setup(); var order = await Order(s);
        using var anonymous = _api.ClientFor(null); using var viewer = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url + "/options", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(Url + "/options", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/complete", Completion(s), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _bruno.GetAsync(Url + $"/orders/{order.Order.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _bruno.GetAsync(Url + $"/recipes/{s.Recipe.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _bruno.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/cancel", new CancelProductionOrderRequest(Guid.NewGuid(), new DateOnly(Year, 5, 13), "Ajena"), Ct)).StatusCode);
        var foreign = await Product(_bruno);
        await AssertCode(await _ana.PostAsJsonAsync(Url + "/recipes", s.Definition with { Id = Guid.NewGuid(), Code = Code(), ProductId = foreign.Id }, Ct), "production_product_not_available");
        await AssertCode(await _ana.PostAsJsonAsync(Url + "/recipes", s.Definition with { Id = Guid.NewGuid(), Code = Code(), Accounts = new(s.Overhead.Code, s.Definition.Accounts.FinishedGoods) }, Ct), "production_account_not_configured");
        var missing = JsonSerializer.SerializeToNode(Completion(s), JsonSerializerOptions.Web)!.AsObject(); Assert.True(missing.Remove("overheadCost"));
        Assert.Equal(HttpStatusCode.BadRequest, (await _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/complete", missing, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _ana.PatchAsJsonAsync(Url + $"/recipes/{s.Recipe.Id}/status", new { }, Ct)).StatusCode);
        await AssertCode(await _ana.GetAsync(Url + "/orders?status=Unknown", Ct), "production_status_invalid");
        await AssertCode(await _ana.GetAsync(Url + $"/orders?from={Year}-12-01&to={Year}-01-01", Ct), "production_date_invalid");
    }

    [Fact]
    public async Task RLS_y_FK_compuestas_protegen_las_cuatro_tablas_y_no_hay_borrado_fisico()
    {
        var s = await Setup(); var foreign = await Product(_bruno);
        await using var connection = new NpgsqlConnection(database.AppConnectionString); await connection.OpenAsync(Ct);
        await using (var check = new NpgsqlCommand("SELECT count(*)=4 AND bool_and(relrowsecurity AND relforcerowsecurity) FROM pg_class WHERE relnamespace='inventory'::regnamespace AND relname IN ('production_recipes','production_recipe_components','production_orders','production_order_materials')", connection))
        { Assert.Equal(true, await check.ExecuteScalarAsync(Ct)); }
        await using (var hidden = new NpgsqlCommand("SELECT count(*) FROM inventory.production_recipes", connection))
        { Assert.Equal(0L, await hidden.ExecuteScalarAsync(Ct)); }
        await using (var immutable = new NpgsqlCommand("SELECT NOT has_table_privilege('erp_runtime','inventory.production_orders','DELETE') AND NOT has_table_privilege('erp_runtime','inventory.production_recipe_components','UPDATE') AND NOT has_table_privilege('erp_runtime','accounting.journal_entries','DELETE')", connection))
        { Assert.Equal(true, await immutable.ExecuteScalarAsync(Ct)); }
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var context = new NpgsqlCommand("SELECT set_config('app.tenant_id',@tenant,true)", connection, transaction))
        { context.Parameters.AddWithValue("tenant", DevelopmentSeeder.TenantAndinaId.ToString()); await context.ExecuteNonQueryAsync(Ct); }
        await using var insert = new NpgsqlCommand("INSERT INTO inventory.production_recipe_components(tenant_id,recipe_id,product_id,quantity) VALUES (@tenant,@recipe,@product,1)", connection, transaction);
        insert.Parameters.AddWithValue("tenant", DevelopmentSeeder.TenantAndinaId); insert.Parameters.AddWithValue("recipe", s.Recipe.Id); insert.Parameters.AddWithValue("product", foreign.Id);
        var error = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync(Ct)); Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        await transaction.RollbackAsync(Ct);
    }

    [Fact]
    public async Task Solo_el_caso_de_produccion_autoriza_sus_movimientos_y_no_se_pierde_valor_por_precision()
    {
        var s = await Setup(); using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var id = Guid.NewGuid(); var request = new InventoryMovementRequest($"production:consumption:{id:D}", "production", "consumption", id,
            s.Warehouse.Id, InventoryMovementKind.Salida, new DateOnly(Year, 5, 12), [new(s.Material.Id, 1m, null)]);
        var error = await Assert.ThrowsAsync<DomainException>(() => scope.ServiceProvider.GetRequiredService<IInventoryMovementService>().RegisterAsync(request, Ct));
        Assert.Equal("inventory_source_invalid", error.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<InventoryStockService>().RegisterProductionAsync(request, null, Ct));
        var order = await Order(s); var body = Completion(s, 0.0001m, 100000m, 0.01m);
        await AssertCode(await _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/complete", body, Ct), "production_valuation_precision");
        await AssertNoEffects(s, order); Assert.Equal(100m, (await Balance(s, s.Material.Id)).Quantity);
        var exact = await Complete(order, Completion(s, 5m, 3m, 0m));
        Assert.Equal(3.3333m, exact.UnitCost); Assert.Equal(10m, exact.Order.TotalCost);
    }

    [Fact]
    public async Task Anulacion_rechaza_valor_no_representable_y_conserva_todos_los_saldos_y_trazas()
    {
        var s = await Setup(); var order = await Order(s);
        await Complete(order, Completion(s, 5m, 3m, 0m));
        await SeedStock(s.Finished.Id, s.Warehouse.Id, 100000m, 2m);
        await AssertCode(await _ana.PostAsJsonAsync(Url + $"/orders/{order.Order.Id}/cancel",
            new CancelProductionOrderRequest(Guid.CreateVersion7(), new DateOnly(Year, 5, 14), "Revisar valoración"), Ct), "production_valuation_precision");
        Assert.Equal((100003m, 2m), await Balance(s, s.Finished.Id)); Assert.Equal(95m, (await Balance(s, s.Material.Id)).Quantity);
        var current = await _ana.GetFromJsonAsync<ProductionOrderResponse>(Url + $"/orders/{order.Order.Id}", Ct);
        Assert.Equal("Completed", current!.Order.Status); Assert.Null(current.ReversalJournalEntryId); Assert.Null(current.ReceiptReturnId);
    }

    private sealed class RejectPosting(IProductionAccountingService inner) : IProductionAccountingService
    {
        public Task<IReadOnlyList<ProductionAccountOption>> GetAccountsAsync(CancellationToken ct) => inner.GetAccountsAsync(ct);
        public Task ValidateAsync(ProductionAccounts accounts, bool requiresOverhead, CancellationToken ct) => inner.ValidateAsync(accounts, requiresOverhead, ct);
        public Task<PostingResult> PostAsync(Guid orderId, DateOnly date, ProductionAccounts accounts, decimal materialCost, decimal overheadCost, CancellationToken ct) =>
            Task.FromException<PostingResult>(new DomainException("production_test_rejection", "Fallo contable controlado tras mover el stock."));
    }
}
