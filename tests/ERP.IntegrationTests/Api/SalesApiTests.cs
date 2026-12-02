using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ERP.BuildingBlocks.Paging;
using ERP.DbMigrator;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class SalesApiTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("customerId")]
    [InlineData("idempotencyKey")]
    [InlineData("warehouseId")]
    [InlineData("lines")]
    [InlineData("productId")]
    [InlineData("quantity")]
    public async Task Confirmar_exige_campos_obligatorios(string missing)
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var line = new JsonObject
        {
            ["productId"] = Guid.NewGuid(),
            ["quantity"] = 1m,
        };
        var request = new JsonObject
        {
            ["customerId"] = Guid.NewGuid(),
            ["idempotencyKey"] = Guid.NewGuid().ToString(),
            ["warehouseId"] = Guid.NewGuid(),
            ["lines"] = new JsonArray(line),
        };
        Assert.True(request.Remove(missing) || line.Remove(missing));

        using var response = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Confirmar_descuenta_stock_contabiliza_costo_reintenta_sin_duplicar_lineas_y_lista_venta()
    {
        var postingCodes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db, SalesPostingSettings(DevelopmentSeeder.TenantAndinaId, postingCodes));
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        await EnsureOpenYearAsync(andina, 2026);
        await CreatePostingAccountsAsync(andina, postingCodes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var request = new ConfirmSaleRequest(customer.Id, new DateOnly(2026, 11, 27),
            $"sales-test:{Guid.NewGuid():D}", warehouse.Id,
            [new SaleLineRequest(product.Id, 4m)]);

        using var response = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sale = (await response.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        Assert.Equal("Confirmed", sale.Status);
        Assert.Equal(customer.Id, sale.CustomerId);
        Assert.Equal(customer.Name, sale.CustomerName);
        Assert.Equal(20m, sale.Total);
        Assert.Single(sale.Lines);
        Assert.NotNull(sale.StockMovementId);
        Assert.NotNull(sale.JournalEntryId);

        using var retryResponse = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);
        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
        var retry = (await retryResponse.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        Assert.Equal(sale.Id, retry.Id);
        Assert.Equal(sale.StockMovementId, retry.StockMovementId);
        Assert.Equal(sale.JournalEntryId, retry.JournalEntryId);
        Assert.Single(retry.Lines);

        var stock = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(6m, Assert.Single(stock!.Items.Items).QuantityOnHand);
        await AssertPostedOnceAsync(sale, product, warehouse, postingCodes);

        var history = await andina.GetFromJsonAsync<PagedResult<SaleResponse>>(
            $"/api/v1/sales?search={Uri.EscapeDataString(sale.Number)}", Ct);
        Assert.Equal(sale.Id, Assert.Single(history!.Items).Id);
        using var foreignRead = await pacifico.GetAsync($"/api/v1/sales/{sale.Id:D}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
    }

    [Fact]
    public async Task Reporte_de_ventas_filtra_por_fecha_y_pagina_en_servidor()
    {
        var postingCodes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db, SalesPostingSettings(DevelopmentSeeder.TenantAndinaId, postingCodes));
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await EnsureOpenYearAsync(andina, 2026);
        await CreatePostingAccountsAsync(andina, postingCodes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);

        var firstRequest = new ConfirmSaleRequest(customer.Id, new DateOnly(2026, 11, 20),
            $"sales-report-first:{Guid.NewGuid():D}", warehouse.Id, [new SaleLineRequest(product.Id, 1m)]);
        var secondRequest = new ConfirmSaleRequest(customer.Id, new DateOnly(2026, 11, 21),
            $"sales-report-second:{Guid.NewGuid():D}", warehouse.Id, [new SaleLineRequest(product.Id, 2m)]);

        Assert.Equal(HttpStatusCode.OK, (await andina.PostAsJsonAsync("/api/v1/sales/confirm", firstRequest, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await andina.PostAsJsonAsync("/api/v1/sales/confirm", secondRequest, Ct)).StatusCode);

        var oneDay = await andina.GetFromJsonAsync<SalesReportResponse>(
            "/api/v1/sales/report?from=2026-11-20&to=2026-11-20&page=1&pageSize=20", Ct);
        Assert.Equal(new DateOnly(2026, 11, 20), oneDay!.From);
        Assert.Equal(1, oneDay.Summary.Count);
        Assert.Equal(5m, oneDay.Summary.Total);
        Assert.Equal(1, oneDay.Items.TotalCount);
        Assert.Equal(new DateOnly(2026, 11, 20), Assert.Single(oneDay.Items.Items).SaleDate);

        var paged = await andina.GetFromJsonAsync<SalesReportResponse>(
            "/api/v1/sales/report?from=2026-11-20&to=2026-11-21&page=1&pageSize=1", Ct);
        Assert.Equal(2, paged!.Summary.Count);
        Assert.Equal(15m, paged.Summary.Total);
        Assert.Equal(2, paged.Items.TotalCount);
        Assert.Single(paged.Items.Items);
        Assert.Equal(1, paged.Items.PageSize);

        using var invalid = await andina.GetAsync(
            "/api/v1/sales/report?from=2026-11-22&to=2026-11-20&page=1&pageSize=20", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal("sales_report_range_invalid", problem!["code"].GetString());
    }

    [Fact]
    public async Task Confirmar_sin_configuracion_contable_rechaza_antes_de_mover_inventario()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var request = new ConfirmSaleRequest(customer.Id, new DateOnly(2026, 11, 27),
            $"sales-missing-accounts:{Guid.NewGuid():D}", warehouse.Id,
            [new SaleLineRequest(product.Id, 1m)]);

        using var response = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal("posting_account_not_configured", problem!["code"].GetString());
        var stock = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(10m, Assert.Single(stock!.Items.Items).QuantityOnHand);
    }

    [Fact]
    public async Task Si_falla_el_asiento_se_revierten_la_venta_y_el_movimiento_de_stock()
    {
        var postingCodes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db, SalesPostingSettings(DevelopmentSeeder.TenantAndinaId, postingCodes));
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await EnsureOpenYearAsync(andina, 2026);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var idempotencyKey = $"sales-rollback:{Guid.NewGuid():D}";
        var request = new ConfirmSaleRequest(customer.Id, new DateOnly(2026, 12, 1),
            idempotencyKey, warehouse.Id, [new SaleLineRequest(product.Id, 2m)]);

        using var response = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal("posting_account_not_available", problem!["code"].GetString());
        var stock = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(10m, Assert.Single(stock!.Items.Items).QuantityOnHand);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var sales = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var accounting = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();
        Assert.Equal(0, await sales.InTenantTransactionAsync(
            token => sales.Sales.CountAsync(sale => sale.IdempotencyKey == idempotencyKey, token), Ct));
        Assert.Equal(0, await inventory.InTenantTransactionAsync(
            token => inventory.InventoryMovements.CountAsync(movement => movement.IdempotencyKey == idempotencyKey, token), Ct));
        Assert.Equal(0, await accounting.InTenantTransactionAsync(
            token => accounting.JournalEntries.CountAsync(entry => entry.IdempotencyKey == idempotencyKey, token), Ct));
    }

    [Fact]
    public async Task Contextos_de_modulos_comparten_conexion_transaccion_y_tenant_RLS()
    {
        await using var api = new ErpApiFactory(db);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        using var unitResponse = await pacifico.PostAsJsonAsync("/api/v1/units",
            new SaveUnitRequest($"U-{suffix}", "Unidad empresa B"), Ct);
        Assert.Equal(HttpStatusCode.Created, unitResponse.StatusCode);
        var unit = (await unitResponse.Content.ReadFromJsonAsync<UnitResponse>(Ct))!;
        using var productResponse = await pacifico.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest($"P-{suffix}", "Producto empresa B", "Product", unit.Id, 1m, "ZeroRated"), Ct);
        Assert.Equal(HttpStatusCode.Created, productResponse.StatusCode);
        var foreignProduct = (await productResponse.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var sales = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var shared = scope.ServiceProvider.GetRequiredService<SharedTenantTransactionContext>();
        var result = await sales.InSharedTenantTransactionAsync(shared, async token =>
        {
            var rootBackend = await sales.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"")
                .SingleAsync(token);
            return await inventory.InTenantTransactionAsync(shared, async innerToken =>
            {
                var sameConnection = ReferenceEquals(sales.Database.GetDbConnection(), inventory.Database.GetDbConnection());
                var childBackend = await inventory.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"")
                    .SingleAsync(innerToken);
                var canReadForeignProduct = await inventory.Products.AnyAsync(product => product.Id == foreignProduct.Id, innerToken);
                return (sameConnection, SameBackend: rootBackend == childBackend, canReadForeignProduct);
            }, token);
        }, Ct);

        Assert.True(result.sameConnection);
        Assert.True(result.SameBackend);
        Assert.False(result.canReadForeignProduct);
    }

    [Fact]
    public async Task Confirmar_rechaza_cliente_de_otra_empresa()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var foreignCustomer = await CreateCustomerAsync(pacifico);
        var request = new ConfirmSaleRequest(foreignCustomer.Id, null, $"foreign:{Guid.NewGuid():D}",
            warehouse.Id, [new SaleLineRequest(product.Id, 1m)]);

        using var response = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Confirmar_rechaza_cliente_inactivo()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        using var deactivated = await andina.PatchAsJsonAsync($"/api/v1/customers/{customer.Id:D}/status",
            new { isActive = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        var request = new ConfirmSaleRequest(customer.Id, null, $"inactive:{Guid.NewGuid():D}",
            warehouse.Id, [new SaleLineRequest(product.Id, 1m)]);

        using var response = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal("sale_customer_inactive", problem!["code"].GetString());
    }

    [Fact]
    public async Task Confirmar_venta_en_periodo_inexistente_o_cerrado_revierte_venta_e_inventario()
    {
        var postingCodes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db, SalesPostingSettings(DevelopmentSeeder.TenantAndinaId, postingCodes));
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePostingAccountsAsync(andina, postingCodes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);

        var missingDate = new DateOnly(2031, 5, 10);
        var missingKey = $"sales-missing-period:{Guid.NewGuid():D}";
        using var missingResponse = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(customer.Id, missingDate, missingKey, warehouse.Id, [new SaleLineRequest(product.Id, 2m)]), Ct);
        await AssertErrorAndRollbackAsync(api, andina, missingResponse, "period_not_found", missingKey, product, warehouse);

        var period = await CreatePeriodAsync(andina, 2031, 5);
        await ClosePeriodAsync(andina, period.Id);
        var closedKey = $"sales-closed-period:{Guid.NewGuid():D}";
        using var closedResponse = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(customer.Id, missingDate, closedKey, warehouse.Id, [new SaleLineRequest(product.Id, 2m)]), Ct);
        await AssertErrorAndRollbackAsync(api, andina, closedResponse, "period_closed", closedKey, product, warehouse);
    }

    [Fact]
    public async Task Reintentar_venta_confirmada_despues_de_cerrar_el_periodo_conserva_su_resultado()
    {
        var postingCodes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db, SalesPostingSettings(DevelopmentSeeder.TenantAndinaId, postingCodes));
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePostingAccountsAsync(andina, postingCodes);
        var period = await CreatePeriodAsync(andina, 2031, 7);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var request = new ConfirmSaleRequest(customer.Id, new DateOnly(2031, 7, 15),
            $"sales-retry-closed:{Guid.NewGuid():D}", warehouse.Id, [new SaleLineRequest(product.Id, 3m)]);

        using var first = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var confirmed = (await first.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;

        await ClosePeriodAsync(andina, period.Id);
        using var retry = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var retried = (await retry.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        Assert.Equal(confirmed.Id, retried.Id);
        Assert.Equal(confirmed.StockMovementId, retried.StockMovementId);
        Assert.Equal(confirmed.JournalEntryId, retried.JournalEntryId);
    }

    private static async Task EnsureOpenYearAsync(HttpClient client, int year)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounting/periods/generate-year", new { year }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<AccountingPeriodResponse> CreatePeriodAsync(HttpClient client, int year, int month)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounting/periods", new { year, month }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
    }

    private static async Task ClosePeriodAsync(HttpClient client, Guid periodId)
    {
        using var response = await client.PostAsJsonAsync($"/api/v1/accounting/periods/{periodId:D}/close", new { reason = "cierre de prueba" }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task AssertErrorAndRollbackAsync(
        ErpApiFactory api,
        HttpClient client,
        HttpResponseMessage response,
        string expectedCode,
        string idempotencyKey,
        ProductResponse product,
        WarehouseResponse warehouse)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal(expectedCode, problem!["code"].GetString());

        var stock = await client.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(10m, Assert.Single(stock!.Items.Items).QuantityOnHand);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var sales = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var accounting = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();
        Assert.Equal(0, await sales.InTenantTransactionAsync(
            token => sales.Sales.CountAsync(sale => sale.IdempotencyKey == idempotencyKey, token), Ct));
        Assert.Equal(0, await inventory.InTenantTransactionAsync(
            token => inventory.InventoryMovements.CountAsync(movement => movement.IdempotencyKey == idempotencyKey, token), Ct));
        Assert.Equal(0, await accounting.InTenantTransactionAsync(
            token => accounting.JournalEntries.CountAsync(entry => entry.IdempotencyKey == idempotencyKey, token), Ct));
    }

    private static async Task<CustomerResponse> CreateCustomerAsync(HttpClient client)
    {
        var number = Random.Shared.NextInt64(1_000_000_000, 10_000_000_000).ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        using var response = await client.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("Cedula", number, "Cliente de venta", null, null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!;
    }

    private static PostingAccountCodes CreatePostingAccountCodes()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        return new PostingAccountCodes($"CASH-{suffix}", $"REV-{suffix}", $"INV-{suffix}",
            $"COGS-{suffix}", $"VAT-{suffix}");
    }

    private static Dictionary<string, string> SalesPostingSettings(
        Guid tenantId, PostingAccountCodes codes)
    {
        var section = $"Sales:PostingAccounts:{tenantId:D}";
        return new Dictionary<string, string>
        {
            [$"{section}:Cash"] = codes.Cash,
            [$"{section}:Revenue"] = codes.Revenue,
            [$"{section}:Inventory"] = codes.Inventory,
            [$"{section}:CostOfGoodsSold"] = codes.CostOfGoodsSold,
            [$"{section}:VatPayable"] = codes.VatPayable,
        };
    }

    private static async Task CreatePostingAccountsAsync(HttpClient client, PostingAccountCodes codes)
    {
        await CreatePostingAccountAsync(client, codes.Cash, "Caja de prueba", "Asset", "Debit");
        await CreatePostingAccountAsync(client, codes.Revenue, "Ventas de prueba", "Income", "Credit");
        await CreatePostingAccountAsync(client, codes.Inventory, "Inventario de prueba", "Asset", "Debit");
        await CreatePostingAccountAsync(client, codes.CostOfGoodsSold, "Costo de ventas de prueba", "Expense", "Debit");
        await CreatePostingAccountAsync(client, codes.VatPayable, "IVA por pagar de prueba", "Liability", "Credit");
    }

    private static async Task CreatePostingAccountAsync(
        HttpClient client, string code, string name, string kind, string normalBalance)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest(code, name, kind, normalBalance, null, true), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<(ProductResponse Product, WarehouseResponse Warehouse)> CreateStockedProductAsync(
        ErpApiFactory api, HttpClient client)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        using var unitResponse = await client.PostAsJsonAsync("/api/v1/units",
            new SaveUnitRequest($"U-{suffix}", "Unidad de prueba"), Ct);
        Assert.Equal(HttpStatusCode.Created, unitResponse.StatusCode);
        var unit = (await unitResponse.Content.ReadFromJsonAsync<UnitResponse>(Ct))!;
        using var productResponse = await client.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest($"P-{suffix}", "Producto de venta", "Product", unit.Id, 5m,
                "ZeroRated", Cost: 3m), Ct);
        Assert.Equal(HttpStatusCode.Created, productResponse.StatusCode);
        var product = (await productResponse.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        using var warehouseResponse = await client.GetAsync("/api/v1/warehouses", Ct);
        Assert.Equal(HttpStatusCode.OK, warehouseResponse.StatusCode);
        var warehouse = (await warehouseResponse.Content.ReadFromJsonAsync<List<WarehouseResponse>>(Ct))!
            .Single(w => w.IsDefault);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var movement = scope.ServiceProvider.GetRequiredService<IInventoryMovementService>();
        var receiptId = Guid.CreateVersion7();
        await movement.RegisterAsync(new InventoryMovementRequest(
            $"purchases:receipt:{receiptId:D}", "purchases", "receipt", receiptId,
            warehouse.Id, InventoryMovementKind.Entrada, new DateOnly(2026, 11, 27),
            [new InventoryMovementLine(product.Id, 10m, 3m)]), Ct);
        return (product, warehouse);
    }

    private async Task AssertPostedOnceAsync(
        SaleResponse sale, ProductResponse product, WarehouseResponse warehouse, PostingAccountCodes postingCodes)
    {
        await using var connection = new NpgsqlConnection(db.AppConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var tenant = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection, transaction))
        {
            tenant.Parameters.AddWithValue("tenant", DevelopmentSeeder.TenantAndinaId.ToString());
            await tenant.ExecuteNonQueryAsync(Ct);
        }

        await using var stock = new NpgsqlCommand("""
            SELECT quantity_on_hand FROM inventory.stock_balances
            WHERE product_id = @product AND warehouse_id = @warehouse;
            """, connection, transaction);
        stock.Parameters.AddWithValue("product", product.Id);
        stock.Parameters.AddWithValue("warehouse", warehouse.Id);
        Assert.Equal(6m, (decimal)(await stock.ExecuteScalarAsync(Ct))!);

        await using var movement = new NpgsqlCommand("""
            SELECT count(*), max(total_cost) FROM inventory.inventory_movements
            WHERE source_module = 'sales' AND source_document_id = @sale;
            """, connection, transaction);
        movement.Parameters.AddWithValue("sale", sale.Id);
        await using (var reader = await movement.ExecuteReaderAsync(Ct))
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal(1L, reader.GetInt64(0));
            Assert.Equal(12m, reader.GetDecimal(1));
        }

        await using var posting = new NpgsqlCommand("""
            SELECT count(*) FROM accounting.journal_entries
            WHERE source_module = 'sales' AND source_document_id = @sale;
            """, connection, transaction);
        posting.Parameters.AddWithValue("sale", sale.Id);
        Assert.Equal(1L, (long)(await posting.ExecuteScalarAsync(Ct))!);

        await using var lines = new NpgsqlCommand("""
            SELECT sum(debit), sum(credit), count(*) FROM accounting.journal_entry_lines
            WHERE journal_entry_id = @entry;
            """, connection, transaction);
        lines.Parameters.AddWithValue("entry", sale.JournalEntryId!.Value);
        await using (var lineReader = await lines.ExecuteReaderAsync(Ct))
        {
            Assert.True(await lineReader.ReadAsync(Ct));
            Assert.Equal(32m, lineReader.GetDecimal(0));
            Assert.Equal(32m, lineReader.GetDecimal(1));
            Assert.Equal(4L, lineReader.GetInt64(2));
        }

        await using var accountCodes = new NpgsqlCommand("""
            SELECT account_code FROM accounting.journal_entry_lines WHERE journal_entry_id = @entry;
            """, connection, transaction);
        accountCodes.Parameters.AddWithValue("entry", sale.JournalEntryId.Value);
        await using (var reader = await accountCodes.ExecuteReaderAsync(Ct))
        {
            var actualCodes = new HashSet<string>(StringComparer.Ordinal);
            while (await reader.ReadAsync(Ct))
            {
                actualCodes.Add(reader.GetString(0));
            }

            var expectedCodes = new[]
            {
                postingCodes.Cash,
                postingCodes.Revenue,
                postingCodes.CostOfGoodsSold,
                postingCodes.Inventory,
            }.Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expectedCodes, actualCodes.Order(StringComparer.Ordinal).ToArray());
        }

        await using var cost = new NpgsqlCommand("""
            SELECT debit FROM accounting.journal_entry_lines
            WHERE journal_entry_id = @entry AND account_code = @code;
            """, connection, transaction);
        cost.Parameters.AddWithValue("entry", sale.JournalEntryId.Value);
        cost.Parameters.AddWithValue("code", postingCodes.CostOfGoodsSold);
        Assert.Equal(12m, (decimal)(await cost.ExecuteScalarAsync(Ct))!);
    }

    private sealed record PostingAccountCodes(
        string Cash,
        string Revenue,
        string Inventory,
        string CostOfGoodsSold,
        string VatPayable);
}
