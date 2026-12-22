using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ERP.BuildingBlocks.Paging;
using ERP.DbMigrator;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Data;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Platform.Dtos;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Reporting.Controllers;
using ERP.Modules.Reporting.Services;
using ERP.Modules.Sales.Data;
using ERP.Modules.Sales.Dtos;
using ERP.Tributario.Sri;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class SalesApiTests(PostgresFixture db)
{
    private static int _invoicePeriodYear = 2090;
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
    public async Task Proforma_se_convierte_en_pedido_y_dos_entregas_parciales_son_idempotentes()
    {
        var codes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db, new Dictionary<string, string>
        {
            ["Sales:Orders:ApprovalLimit"] = "15",
        });
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await EnsureOpenYearAsync(andina, today.Year);
        await CreatePostingAccountsAsync(andina, codes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);

        using var quoteResponse = await andina.PostAsJsonAsync("/api/v1/sales/proformas",
            new CreateProformaRequest(customer.Id, today.AddDays(5),
                [new ProformaLineRequest(product.Id, 3m)]), Ct);
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        var proforma = (await quoteResponse.Content.ReadFromJsonAsync<ProformaResponse>(Ct))!;
        Assert.Equal(15m, proforma.Total);
        Assert.Equal("Vigente", proforma.Status);

        using var conversion = await andina.PostAsJsonAsync($"/api/v1/sales/proformas/{proforma.Id:D}/convert",
            new ConvertProformaRequest(), Ct);
        Assert.Equal(HttpStatusCode.OK, conversion.StatusCode);
        var order = (await conversion.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal("Aprobado", order.Status);
        Assert.Equal(3m, Assert.Single(order.Lines).PendingQuantity);

        using var foreign = await pacifico.GetAsync($"/api/v1/sales/orders/{order.Id:D}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        await AssertNoOrderSaleOrMovementAsync(api, customer.Id, []);
        var initialStock = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(10m, Assert.Single(initialStock!.Items.Items).QuantityOnHand);

        var firstRequest = new ConfirmSalesOrderDeliveryRequest("delivery:first", warehouse.Id, today,
            [new DeliveryLineRequest(order.Lines[0].Id, 1m)]);
        using var firstResponse = await andina.PostAsJsonAsync($"/api/v1/sales/orders/{order.Id:D}/deliveries", firstRequest, Ct);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        var first = (await firstResponse.Content.ReadFromJsonAsync<SalesOrderDeliveryResponse>(Ct))!;
        Assert.NotEqual(Guid.Empty, first.SaleId);
        Assert.NotNull(first.StockMovementId);
        Assert.NotNull(first.JournalEntryId);

        using var retryResponse = await andina.PostAsJsonAsync($"/api/v1/sales/orders/{order.Id:D}/deliveries", firstRequest, Ct);
        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
        var retry = (await retryResponse.Content.ReadFromJsonAsync<SalesOrderDeliveryResponse>(Ct))!;
        Assert.Equal(first.Id, retry.Id);
        Assert.Equal(first.SaleId, retry.SaleId);
        Assert.Equal(first.StockMovementId, retry.StockMovementId);

        var alteredRetryRequest = firstRequest with
        {
            Lines = [new DeliveryLineRequest(order.Lines[0].Id, 2m)],
        };
        using var alteredRetry = await andina.PostAsJsonAsync(
            $"/api/v1/sales/orders/{order.Id:D}/deliveries", alteredRetryRequest, Ct);
        Assert.Equal(HttpStatusCode.Conflict, alteredRetry.StatusCode);
        Assert.Equal("sales_delivery_idempotency_conflict", (await alteredRetry.Content
            .ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!["code"].GetString());

        var duplicateLineRequest = new ConfirmSalesOrderDeliveryRequest("delivery:duplicate-line", warehouse.Id, today,
            [new DeliveryLineRequest(order.Lines[0].Id, 1m), new DeliveryLineRequest(order.Lines[0].Id, 1m)]);
        using var duplicateLineResponse = await andina.PostAsJsonAsync(
            $"/api/v1/sales/orders/{order.Id:D}/deliveries", duplicateLineRequest, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, duplicateLineResponse.StatusCode);
        Assert.Equal("sales_delivery_duplicate_lines", (await duplicateLineResponse.Content
            .ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!["code"].GetString());

        var overdelivery = new ConfirmSalesOrderDeliveryRequest("delivery:over", warehouse.Id, today,
            [new DeliveryLineRequest(order.Lines[0].Id, 3m)]);
        using var overdeliveryResponse = await andina.PostAsJsonAsync(
            $"/api/v1/sales/orders/{order.Id:D}/deliveries", overdelivery, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overdeliveryResponse.StatusCode);
        Assert.Equal("sales_order_overdelivery", (await overdeliveryResponse.Content
            .ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!["code"].GetString());

        var secondRequest = new ConfirmSalesOrderDeliveryRequest("delivery:second", warehouse.Id, today,
            [new DeliveryLineRequest(order.Lines[0].Id, 1m)]);
        using var secondResponse = await andina.PostAsJsonAsync($"/api/v1/sales/orders/{order.Id:D}/deliveries", secondRequest, Ct);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        var second = (await secondResponse.Content.ReadFromJsonAsync<SalesOrderDeliveryResponse>(Ct))!;
        Assert.NotEqual(first.SaleId, second.SaleId);

        using var closeResponse = await andina.PostAsJsonAsync($"/api/v1/sales/orders/{order.Id:D}/close",
            new CloseSalesOrderRequest("Cliente cancela el saldo"), Ct);
        Assert.Equal(HttpStatusCode.OK, closeResponse.StatusCode);
        var closed = (await closeResponse.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal("Cerrado", closed.Status);
        Assert.Equal(1m, Assert.Single(closed.Lines).CancelledQuantity);
        Assert.Equal(0m, closed.Lines[0].PendingQuantity);
        Assert.Equal(2, closed.Deliveries.Count);

        var stock = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(8m, Assert.Single(stock!.Items.Items).QuantityOnHand);
        await AssertNoOrderSaleOrMovementAsync(api, customer.Id, [first.SaleId, second.SaleId]);
    }

    [Fact]
    public async Task Conversion_de_proforma_por_encima_del_limite_requiere_revision_y_registra_rechazo()
    {
        await using var api = new ErpApiFactory(db, new Dictionary<string, string>
        {
            ["Sales:Orders:ApprovalLimit"] = "10",
        });
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (product, _) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        using var quoteResponse = await andina.PostAsJsonAsync("/api/v1/sales/proformas",
            new CreateProformaRequest(customer.Id, today.AddDays(5),
                [new ProformaLineRequest(product.Id, 3m)]), Ct);
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        var proforma = (await quoteResponse.Content.ReadFromJsonAsync<ProformaResponse>(Ct))!;

        using var conversion = await andina.PostAsJsonAsync($"/api/v1/sales/proformas/{proforma.Id:D}/convert",
            new ConvertProformaRequest(), Ct);
        Assert.Equal(HttpStatusCode.OK, conversion.StatusCode);
        var order = (await conversion.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal("PendienteAprobacion", order.Status);

        using var rejected = await andina.PostAsJsonAsync($"/api/v1/sales/orders/{order.Id:D}/reject",
            new ReviewSalesOrderRequest("Se requiere autorización comercial"), Ct);
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        var result = (await rejected.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal("Rechazado", result.Status);
        Assert.Equal("Rechazado", result.ReviewDecision);
        Assert.Equal("Se requiere autorización comercial", result.ReviewReason);
        Assert.NotNull(result.ReviewedBy);
        Assert.NotNull(result.ReviewedAtUtc);
    }

    [Fact]
    public async Task Proforma_detalle_listado_conversion_reintento_y_aprobacion()
    {
        await using var api = new ErpApiFactory(db, new Dictionary<string, string>
        {
            ["Sales:Orders:ApprovalLimit"] = "10",
        });
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (product, _) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        using var quoteResponse = await andina.PostAsJsonAsync("/api/v1/sales/proformas",
            new CreateProformaRequest(customer.Id, today.AddDays(5),
                [new ProformaLineRequest(product.Id, 3m)]), Ct);
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        var proforma = (await quoteResponse.Content.ReadFromJsonAsync<ProformaResponse>(Ct))!;

        using var detailResponse = await andina.GetAsync($"/api/v1/sales/proformas/{proforma.Id:D}", Ct);
        var detail = (await detailResponse.Content.ReadFromJsonAsync<ProformaResponse>(Ct))!;
        Assert.Equal(proforma.Id, detail.Id);
        Assert.Single(detail.Lines);
        var proformaPage = await andina.GetFromJsonAsync<PagedResult<ProformaListItem>>(
            "/api/v1/sales/proformas?page=1&pageSize=20", Ct);
        Assert.Contains(proforma.Id, proformaPage!.Items.Select(item => item.Id));

        using var conversion = await andina.PostAsJsonAsync($"/api/v1/sales/proformas/{proforma.Id:D}/convert",
            new ConvertProformaRequest(), Ct);
        Assert.Equal(HttpStatusCode.OK, conversion.StatusCode);
        var order = (await conversion.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal("PendienteAprobacion", order.Status);

        using var retry = await andina.PostAsJsonAsync($"/api/v1/sales/proformas/{proforma.Id:D}/convert",
            new ConvertProformaRequest(), Ct);
        var retried = (await retry.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal(order.Id, retried.Id);
        var orderPage = await andina.GetFromJsonAsync<PagedResult<SalesOrderListItem>>(
            "/api/v1/sales/orders?page=1&pageSize=20", Ct);
        Assert.Contains(order.Id, orderPage!.Items.Select(item => item.Id));

        using var approval = await andina.PostAsJsonAsync($"/api/v1/sales/orders/{order.Id:D}/approve",
            new ReviewSalesOrderRequest("Autorizado por el supervisor"), Ct);
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        var approved = (await approval.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal("Aprobado", approved.Status);
        Assert.Equal("Aprobado", approved.ReviewDecision);
        Assert.Equal("Autorizado por el supervisor", approved.ReviewReason);
        Assert.NotNull(approved.ReviewedBy);
        Assert.NotNull(approved.ReviewedAtUtc);
        using var orderDetail = await andina.GetAsync($"/api/v1/sales/orders/{order.Id:D}", Ct);
        Assert.Equal(order.Id, (await orderDetail.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!.Id);
        await AssertNoOrderSaleOrMovementAsync(api, customer.Id, []);
    }

    [Fact]
    public async Task Proforma_rechaza_vigencia_vencida_líneas_vacías_y_cliente_inexistente()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var customer = await CreateCustomerAsync(andina);
        var line = new ProformaLineRequest(Guid.NewGuid(), 1m);

        using var expired = await andina.PostAsJsonAsync("/api/v1/sales/proformas",
            new CreateProformaRequest(customer.Id, today.AddDays(-1), [line]), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, expired.StatusCode);
        Assert.Equal("sales_proforma_validity_invalid", (await expired.Content
            .ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!["code"].GetString());

        using var empty = await andina.PostAsJsonAsync("/api/v1/sales/proformas",
            new CreateProformaRequest(customer.Id, today, []), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
        Assert.Equal("sales_proforma_lines_required", (await empty.Content
            .ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!["code"].GetString());

        using var missingCustomer = await andina.PostAsJsonAsync("/api/v1/sales/proformas",
            new CreateProformaRequest(Guid.NewGuid(), today, [line]), Ct);
        Assert.Equal(HttpStatusCode.NotFound, missingCustomer.StatusCode);
    }

    [Fact]
    public async Task Entrega_con_stock_insuficiente_no_confirma_venta_ni_descuenta_existencias()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        using var quoteResponse = await andina.PostAsJsonAsync("/api/v1/sales/proformas",
            new CreateProformaRequest(customer.Id, today.AddDays(5),
                [new ProformaLineRequest(product.Id, 11m)]), Ct);
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        var proforma = (await quoteResponse.Content.ReadFromJsonAsync<ProformaResponse>(Ct))!;
        using var conversion = await andina.PostAsJsonAsync($"/api/v1/sales/proformas/{proforma.Id:D}/convert",
            new ConvertProformaRequest(), Ct);
        Assert.Equal(HttpStatusCode.OK, conversion.StatusCode);
        var order = (await conversion.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;

        using var delivery = await andina.PostAsJsonAsync($"/api/v1/sales/orders/{order.Id:D}/deliveries",
            new ConfirmSalesOrderDeliveryRequest($"short-stock:{Guid.NewGuid():D}", warehouse.Id, today,
                [new DeliveryLineRequest(order.Lines[0].Id, 11m)]), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, delivery.StatusCode);
        var problem = (await delivery.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!;
        Assert.Equal("inventory_insufficient_stock", problem["code"].GetString());
        using var orderResponse = await andina.GetAsync($"/api/v1/sales/orders/{order.Id:D}", Ct);
        var unchanged = (await orderResponse.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal("Aprobado", unchanged.Status);
        Assert.Equal(11m, Assert.Single(unchanged.Lines).PendingQuantity);
        Assert.Empty(unchanged.Deliveries);
        var stock = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(10m, Assert.Single(stock!.Items.Items).QuantityOnHand);
        await AssertNoOrderSaleOrMovementAsync(api, customer.Id, []);
    }

    [Fact]
    public async Task Fallo_contable_revierte_entrega_venta_y_movimiento_de_inventario()
    {
        var deliveryDate = new DateOnly(2074, 3, 15);
        var codes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePostingAccountsAsync(andina, codes);
        var period = await CreatePeriodAsync(andina, deliveryDate.Year, deliveryDate.Month);
        await ClosePeriodAsync(andina, period.Id);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        using var quoteResponse = await andina.PostAsJsonAsync("/api/v1/sales/proformas",
            new CreateProformaRequest(customer.Id, today.AddDays(5),
                [new ProformaLineRequest(product.Id, 1m)]), Ct);
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        var proforma = (await quoteResponse.Content.ReadFromJsonAsync<ProformaResponse>(Ct))!;
        using var conversion = await andina.PostAsJsonAsync($"/api/v1/sales/proformas/{proforma.Id:D}/convert",
            new ConvertProformaRequest(), Ct);
        Assert.Equal(HttpStatusCode.OK, conversion.StatusCode);
        var order = (await conversion.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        using var delivery = await andina.PostAsJsonAsync($"/api/v1/sales/orders/{order.Id:D}/deliveries",
            new ConfirmSalesOrderDeliveryRequest($"closed-period:{Guid.NewGuid():D}", warehouse.Id, deliveryDate,
                [new DeliveryLineRequest(order.Lines[0].Id, 1m)]), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, delivery.StatusCode);
        var problem = (await delivery.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct))!;
        Assert.Equal("period_closed", problem["code"].GetString());
        using var orderResponse = await andina.GetAsync($"/api/v1/sales/orders/{order.Id:D}", Ct);
        var unchanged = (await orderResponse.Content.ReadFromJsonAsync<SalesOrderResponse>(Ct))!;
        Assert.Equal("Aprobado", unchanged.Status);
        Assert.Equal(1m, Assert.Single(unchanged.Lines).PendingQuantity);
        Assert.Empty(unchanged.Deliveries);
        var stock = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(10m, Assert.Single(stock!.Items.Items).QuantityOnHand);
        await AssertNoOrderSaleOrMovementAsync(api, customer.Id, []);
    }

    [Fact]
    public async Task Confirmar_descuenta_stock_contabiliza_costo_reintenta_sin_duplicar_lineas_y_lista_venta()
    {
        var postingCodes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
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
        Assert.Matches(@"^V-\d{6}$", sale.Number);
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
        Assert.Equal(sale.Number, retry.Number);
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

    [Theory]
    [InlineData(null, "05")]
    [InlineData("1799999990001", "04")]
    public async Task Venta_a_credito_usa_cuentas_por_cobrar_y_consulta_antiguedad_por_cliente(string? ruc, string expectedAtsCode)
    {
        var codes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        await EnsureOpenYearAsync(andina, 2026);
        await CreatePostingAccountsAsync(andina, codes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina, ruc);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var dueDates = new[] { today, today.AddDays(-15), today.AddDays(-45), today.AddDays(-75), today.AddDays(-100) };
        var sales = new List<SaleResponse>();
        ConfirmSaleRequest? firstRequest = null;
        foreach (var dueDate in dueDates)
        {
            var request = new ConfirmSaleRequest(customer.Id, dueDate, $"sales-credit:{Guid.NewGuid():D}",
                warehouse.Id, [new SaleLineRequest(product.Id, 1m)], IsCredit: true, DueDate: dueDate);
            using var response = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var sale = (await response.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
            Assert.True(sale.IsCredit);
            Assert.Equal(dueDate, sale.DueDate);
            sales.Add(sale);
            firstRequest ??= request;
        }
        using var retryResponse = await andina.PostAsJsonAsync("/api/v1/sales/confirm", firstRequest, Ct);
        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
        Assert.Equal(sales[0].Id, (await retryResponse.Content.ReadFromJsonAsync<SaleResponse>(Ct))!.Id);

        var correctionRequest = new ReturnSaleRequest(Guid.CreateVersion7(), today, "Ajuste parcial de cartera", true,
            [new ReturnSaleLineRequest(Assert.Single(sales[0].Lines).Id, 0.5m)]);
        using var correctionResponse = await andina.PostAsJsonAsync(
            $"/api/v1/sales/{sales[0].Id:D}/returns", correctionRequest, Ct);
        Assert.Equal(HttpStatusCode.OK, correctionResponse.StatusCode);
        var correction = (await correctionResponse.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!;
        var atsUrl = $"/api/v1/reporting/ats/preview?year={today.Year}&month={today.Month}";
        var ats = (await andina.GetFromJsonAsync<AtsPreviewResponse>(atsUrl, Ct))!;
        var atsSale = Assert.Single(ats.Documents, row => row.DocumentId == sales[0].Id);
        Assert.Equal(expectedAtsCode, atsSale.CounterpartyAtsCode);
        Assert.Contains(atsSale.Issues, issue => issue.Code == "ats_sale_manual_support_missing");
        Assert.Contains(ats.Documents, row => row.DocumentId == correction.CorrectionId && row.Kind == "saleReturn");

        var statement = await andina.GetFromJsonAsync<CustomerStatement>(
            $"/api/v1/sales/customers/{customer.Id:D}/statement", Ct);
        Assert.Equal(sales.Sum(sale => sale.Total) - correction.CreditNote.Total, statement!.Outstanding);
        Assert.Equal(sales[0].Total - correction.CreditNote.Total, statement.Aging.Current);
        Assert.Equal(sales[1].Total, statement.Aging.Days1To30);
        Assert.Equal(sales[2].Total, statement.Aging.Days31To60);
        Assert.Equal(sales[3].Total, statement.Aging.Days61To90);
        Assert.Equal(sales[4].Total, statement.Aging.Over90);
        Assert.Contains(statement.Items, item => item.Status == "Vencida");
        Assert.Contains(statement.Items, item => item.Status == "Pendiente");
        using var foreignRead = await pacifico.GetAsync(
            $"/api/v1/sales/customers/{customer.Id:D}/statement", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
        var history = await andina.GetFromJsonAsync<PagedResult<SaleResponse>>(
            $"/api/v1/sales?customerId={customer.Id:D}&status=Confirmed", Ct);
        Assert.Equal(5, history!.Items.Count);
    }

    [Fact]
    public async Task Venta_con_factura_fisica_conserva_su_comprobante_y_coteja_totales_para_el_ats()
    {
        var codes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var date = new DateOnly(2067, 3, 5);
        await CreatePeriodAsync(andina, date.Year, date.Month);
        await CreatePostingAccountsAsync(andina, codes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var fiscal = new SaleFiscalDocumentRequest("01", "F", "001", "002", "000000007", "1234567890", false,
            0m, 5m, 0m, 0m, ["01"]);
        const string confirmUrl = "/api/v1/sales/confirm";
        var request = new ConfirmSaleRequest(customer.Id, date, Guid.NewGuid().ToString("D"), warehouse.Id,
            [new SaleLineRequest(product.Id, 1m)], FiscalDocument: fiscal);

        using var invalid = await andina.PostAsJsonAsync(confirmUrl, request with { FiscalDocument = fiscal with { ZeroRateBase = 4m } }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("ats_sale_fiscal_totals_mismatch", (await invalid.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());
        using var simulated = await andina.PostAsJsonAsync(confirmUrl, request with { SimulateElectronicInvoice = true }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, simulated.StatusCode);
        Assert.Equal("sale_fiscal_simulation_conflict", (await simulated.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());
        using var response = await andina.PostAsJsonAsync(confirmUrl, request, Ct);
        response.EnsureSuccessStatusCode();
        var sale = (await response.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var saved = (await andina.GetFromJsonAsync<SaleResponse>($"/api/v1/sales/{sale.Id:D}", Ct))!;
        Assert.Equal("000000007", saved.FiscalDocument!.Sequential);
        Assert.Equal(customer.IdentificationNumber, saved.FiscalDocument.CustomerIdentificationNumber);
        Assert.Equal(5m, saved.Total);
        using var foreignSale = await pacifico.GetAsync($"/api/v1/sales/{sale.Id:D}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignSale.StatusCode);
        const string previewUrl = "/api/v1/reporting/ats/preview?year=2067&month=3";
        var period = (await andina.GetFromJsonAsync<AtsPreviewResponse>(previewUrl, Ct))!;
        var source = Assert.Single(period.Documents, row => row.DocumentId == sale.Id);
        Assert.Empty(source.Issues);
        Assert.False(period.CanExport);
        var foreign = (await pacifico.GetFromJsonAsync<AtsPreviewResponse>(previewUrl, Ct))!;
        Assert.DoesNotContain(foreign.Documents, row => row.DocumentId == sale.Id);

        const string exportUrl = "/api/v1/reporting/ats/export";
        var export = new AtsExportRequest(2067, 3, PeriodReviewed: true);
        using var unreviewed = await andina.PostAsJsonAsync(exportUrl, export with { PeriodReviewed = false }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unreviewed.StatusCode);
        var reviewed = (await andina.GetFromJsonAsync<AtsPreviewResponse>(previewUrl + "&periodReviewed=true", Ct))!;
        Assert.True(reviewed.CanExport, string.Join("; ", reviewed.Issues.Concat(reviewed.Documents.SelectMany(row => row.Issues))));
        using var foreignExport = await pacifico.PostAsJsonAsync(exportUrl, export, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignExport.StatusCode);
        using var downloaded = await andina.PostAsJsonAsync(exportUrl, export, Ct);
        downloaded.EnsureSuccessStatusCode();
        Assert.Equal("application/xml", downloaded.Content.Headers.ContentType?.MediaType);
        var bytes = await downloaded.Content.ReadAsByteArrayAsync(Ct);
        using var stream = new MemoryStream(bytes);
        var xml = await XDocument.LoadAsync(stream, LoadOptions.None, Ct);
        Assert.Empty(AtsSchemaValidator.Validate(xml));
        Assert.Equal("5.00", xml.Root!.Element("totalVentas")!.Value);
        Assert.Equal("COMERCIAL ANDINA DEMO SA", xml.Root.Element("razonSocial")!.Value);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        Assert.True(await HasAtsExportAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2067, 3, 1), digest));
        Assert.False(await HasAtsExportAsync(DevelopmentSeeder.TenantPacificoId, new DateOnly(2067, 3, 1), digest));

        var withholdingUrl = $"/api/v1/sales/{sale.Id:D}/received-withholdings";
        var withholdingRequest = new RegisterReceivedWithholdingRequest(date.AddMonths(1), "9876543210", 0.50m, 0m);
        using var foreignWrite = await pacifico.PostAsJsonAsync(withholdingUrl, withholdingRequest, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignWrite.StatusCode);
        using var excessVat = await andina.PostAsJsonAsync(withholdingUrl, withholdingRequest with { Vat = 0.01m }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, excessVat.StatusCode);
        using var registered = await andina.PostAsJsonAsync(withholdingUrl, withholdingRequest, Ct);
        registered.EnsureSuccessStatusCode();
        var withholding = (await registered.Content.ReadFromJsonAsync<SaleReceivedWithholdingResponse>(Ct))!;
        using var replay = await andina.PostAsJsonAsync(withholdingUrl, withholdingRequest, Ct);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(withholding, await replay.Content.ReadFromJsonAsync<SaleReceivedWithholdingResponse>(Ct));
        using var conflict = await andina.PostAsJsonAsync(withholdingUrl, withholdingRequest with { IncomeTax = 0.60m }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Single((await andina.GetFromJsonAsync<SaleReceivedWithholdingResponse[]>(withholdingUrl, Ct))!);

        var march = (await andina.GetFromJsonAsync<AtsPreviewResponse>(previewUrl, Ct))!;
        Assert.DoesNotContain(march.Documents, row => row.DocumentId == withholding.Id);
        const string aprilUrl = "/api/v1/reporting/ats/preview?year=2067&month=4";
        var april = (await andina.GetFromJsonAsync<AtsPreviewResponse>(aprilUrl, Ct))!;
        var reported = Assert.Single(april.Documents, row => row.DocumentId == withholding.Id);
        Assert.Equal(sale.Id, reported.OriginDocumentId);
        Assert.Equal(0.50m, reported.IncomeTaxWithheld);
        Assert.Contains(reported.Issues, issue => issue.Code == "ats_sale_withholding_group_unavailable");
        var foreignApril = (await pacifico.GetFromJsonAsync<AtsPreviewResponse>(aprilUrl, Ct))!;
        Assert.DoesNotContain(foreignApril.Documents, row => row.DocumentId == withholding.Id);

        using var canceled = await andina.PostAsJsonAsync($"/api/v1/sales/{sale.Id:D}/cancel",
            new CancelSaleRequest(Guid.NewGuid(), date, "Anulación de prueba", RefundConfirmed: true), Ct);
        canceled.EnsureSuccessStatusCode();
        var corrected = (await andina.GetFromJsonAsync<AtsPreviewResponse>(previewUrl + "&periodReviewed=true", Ct))!;
        var cancellation = Assert.Single(corrected.Documents, row => row.Kind == "saleCancellation" && row.OriginDocumentId == sale.Id);
        Assert.Contains(cancellation.Issues, issue => issue.Code == "ats_correction_fiscal_support_missing");
        Assert.False(corrected.CanExport);
        var unrelated = (await pacifico.GetFromJsonAsync<AtsPreviewResponse>(previewUrl, Ct))!;
        Assert.DoesNotContain(unrelated.Documents, row => row.DocumentId == cancellation.DocumentId);
        using var blocked = await andina.PostAsJsonAsync(exportUrl, export, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
    }

    private async Task<bool> HasAtsExportAsync(Guid tenantId, DateOnly month, string sha256)
    {
        await using var connection = new NpgsqlConnection(db.AppConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var tenant = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection, transaction);
        tenant.Parameters.AddWithValue("tenant", tenantId.ToString("D"));
        await tenant.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM platform.ats_exports WHERE month = @month AND sha256 = @sha256 AND normative_version <> '')
            """, connection, transaction);
        command.Parameters.AddWithValue("month", month);
        command.Parameters.AddWithValue("sha256", sha256);
        return (bool)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task Cobro_bancario_aplica_al_saldo_con_asiento_y_reintento_idempotente()
    {
        var codes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var date = new DateOnly(2064, 3, 5);
        await CreatePeriodAsync(andina, date.Year, date.Month);
        await CreatePostingAccountsAsync(andina, codes);
        const string bankUrl = "/api/v1/purchase-bank-accounts";
        using var bankResponse = await andina.PostAsJsonAsync(bankUrl, new CreatePurchaseBankAccountRequest("Banco de cobros", "0123", codes.Cash), Ct);
        bankResponse.EnsureSuccessStatusCode();
        var bank = (await bankResponse.Content.ReadFromJsonAsync<PurchaseBankAccountResponse>(Ct))!;
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        using var saleResponse = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(customer.Id, date, Guid.NewGuid().ToString("D"), warehouse.Id,
                [new SaleLineRequest(product.Id, 2m)], IsCredit: true, DueDate: date.AddDays(10)), Ct);
        saleResponse.EnsureSuccessStatusCode();
        var sale = (await saleResponse.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var url = $"/api/v1/sales/{sale.Id:D}/collections";
        var request = new RegisterSaleCollectionRequest(Guid.NewGuid(), date, 4m, bank.Id, " DEP-001 ");
        using var foreignSale = await pacifico.PostAsJsonAsync(url, request, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignSale.StatusCode);

        using var created = await andina.PostAsJsonAsync(url, request, Ct);
        created.EnsureSuccessStatusCode();
        var collection = (await created.Content.ReadFromJsonAsync<SaleCollectionResponse>(Ct))!;
        Assert.Equal(6m, collection.BalanceAfter);
        Assert.Equal("DEP-001", collection.Reference);
        using var retry = await andina.PostAsJsonAsync(url, request, Ct);
        retry.EnsureSuccessStatusCode();
        Assert.Equal(collection, await retry.Content.ReadFromJsonAsync<SaleCollectionResponse>(Ct));
        using var excess = await andina.PostAsJsonAsync(url, request with { IdempotencyKey = Guid.NewGuid(), Amount = 7m }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, excess.StatusCode);
        var journal = (await andina.GetFromJsonAsync<JournalEntryResponse>(
            $"/api/v1/journal-entries/{collection.JournalEntryId:D}", Ct))!;
        Assert.Equal(collection.Id, journal.SourceDocumentId);
        Assert.Equal("collection", journal.SourceDocumentType);
        Assert.Contains(journal.Lines, line => line.AccountCode == codes.Cash && line.Debit == 4m && line.Credit == 0m);
        Assert.Contains(journal.Lines, line => line.AccountCode == codes.Receivable && line.Credit == 4m && line.Debit == 0m);
        await AssertBankCollectionReconciliationAsync(andina, pacifico, bank.Id, collection);

        var statementUrl = $"/api/v1/sales/customers/{customer.Id:D}/statement";
        Assert.Equal(6m, (await andina.GetFromJsonAsync<CustomerStatement>(statementUrl, Ct))!.Outstanding);
        using var settled = await andina.PostAsJsonAsync(url,
            request with { IdempotencyKey = Guid.NewGuid(), Amount = 6m, Reference = "DEP-002" }, Ct);
        settled.EnsureSuccessStatusCode();
        Assert.Empty((await andina.GetFromJsonAsync<CustomerStatement>(statementUrl, Ct))!.Items);
    }

    private static async Task AssertBankCollectionReconciliationAsync(HttpClient andina, HttpClient pacifico, Guid bankId,
        SaleCollectionResponse collection)
    {
        var root = $"/api/v1/purchase-bank-accounts/{bankId:D}";
        using var import = await andina.PostAsJsonAsync($"{root}/statements/import", new BankStatementCsvRequest("""
            date,reference,amount,description
            2064-03-05,dep-001,4.00,Cobro
            2064-03-06,DEP-OTRO,4.00,Otro cobro
            """), Ct);
        import.EnsureSuccessStatusCode();
        var route = $"{root}/reconciliation/movements";
        var movements = (await andina.GetFromJsonAsync<PagedResult<BankMovementResponse>>(route, Ct))!.Items;
        var target = Assert.Single(movements, row => row.Reference == "dep-001");
        var other = Assert.Single(movements, row => row.Id != target.Id);
        var candidatesUrl = $"{route}/{target.Id:D}/collection-candidates";
        var candidates = (await andina.GetFromJsonAsync<PagedResult<BankCollectionInfo>>(candidatesUrl, Ct))!;
        Assert.Equal(collection.Id, Assert.Single(candidates.Items).Id);

        var request = new ReconcileBankCollectionRequest(collection.Id);
        var matchUrl = $"{route}/{target.Id:D}/match-collection";
        using var foreign = await pacifico.PostAsJsonAsync(matchUrl, request, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var linked = await andina.PostAsJsonAsync(matchUrl, request, Ct);
        linked.EnsureSuccessStatusCode();
        var reconciled = (await linked.Content.ReadFromJsonAsync<BankMovementResponse>(Ct))!;
        Assert.Equal(collection.Id, reconciled.CollectionId);
        Assert.Equal(collection.JournalEntryId, reconciled.JournalEntryId);
        using var retry = await andina.PostAsJsonAsync(matchUrl, request, Ct);
        retry.EnsureSuccessStatusCode();
        Assert.Equal(reconciled, await retry.Content.ReadFromJsonAsync<BankMovementResponse>(Ct));
        using var duplicate = await andina.PostAsJsonAsync($"{route}/{other.Id:D}/match-collection", request, Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var reconciledPage = (await andina.GetFromJsonAsync<PagedResult<BankMovementResponse>>($"{route}?reconciled=true", Ct))!;
        Assert.Equal(reconciled, Assert.Single(reconciledPage.Items));
        var otherCandidates = (await andina.GetFromJsonAsync<PagedResult<BankCollectionInfo>>(
            $"{route}/{other.Id:D}/collection-candidates", Ct))!;
        Assert.Empty(otherCandidates.Items);
    }

    [Fact]
    public async Task Anular_venta_mixta_devuelve_el_stock_y_emite_la_nota_simulada_una_vez()
    {
        var postingCodes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePostingAccountsAsync(andina, postingCodes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var serviceCode = $"S-{Guid.NewGuid():N}"[..18];
        using var created = await andina.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest(serviceCode, "Servicio de venta", "Service", product.UnitId, 7m, "ZeroRated"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var service = (await created.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        var date = new DateOnly(2092, 11, 20);
        using var opened = await andina.PostAsJsonAsync("/api/v1/accounting/periods", new { year = date.Year, month = date.Month }, Ct);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        var period = (await opened.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
        using var confirmed = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(customer.Id, date, $"sales-cancel:{Guid.NewGuid():D}", warehouse.Id,
                [new SaleLineRequest(product.Id, 4m), new SaleLineRequest(service.Id, 1m)]), Ct);
        Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync(Ct));
        var sale = (await confirmed.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var path = $"/api/v1/sales/{sale.Id}/cancel";
        var request = new CancelSaleRequest(Guid.CreateVersion7(), date, "Reintegro confirmado", true);

        using var closed = await andina.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/close", new { reason = "Cierre de prueba" }, Ct);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        using var blocked = await andina.PostAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        var kardexPath = $"/api/v1/products/{product.Id}/kardex?warehouseId={warehouse.Id}";
        var before = (await andina.GetFromJsonAsync<KardexResponse>(kardexPath, Ct))!;
        Assert.Equal(6m, before.QuantityOnHand);
        using var reopened = await andina.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/reopen", new { reason = "Reapertura para corregir" }, Ct);
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);

        using var cancelled = await andina.PostAsJsonAsync(path, request, Ct);
        Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync(Ct));
        var result = (await cancelled.Content.ReadFromJsonAsync<SaleCancellationResponse>(Ct))!;
        Assert.False(result.AlreadyProcessed);
        Assert.Equal(12m, result.StockCost);
        Assert.Equal("Simulada", result.CreditNote.Status);
        Assert.Equal(sale.Id, result.CreditNote.OriginalSaleId);
        Assert.Equal(27m, result.CreditNote.Total);
        var kardex = (await andina.GetFromJsonAsync<KardexResponse>(kardexPath, Ct))!;
        Assert.Equal(10m, kardex.QuantityOnHand);
        var returned = Assert.Single(kardex.Entries.Items, e => e.MovementId == result.StockMovementId);
        Assert.Equal(sale.StockMovementId, returned.SourceDocumentId);
        var reversal = (await andina.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{result.JournalEntryId}", Ct))!;
        Assert.Equal(sale.JournalEntryId, reversal.SourceDocumentId);
        Assert.Contains(result.CreditNote.Reference, reversal.Description, StringComparison.Ordinal);

        using var retry = await andina.PostAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(result with { AlreadyProcessed = true }, await retry.Content.ReadFromJsonAsync<SaleCancellationResponse>(Ct));
    }

    [Fact]
    public async Task Devolver_dos_de_cuatro_restituye_seis_dolares_y_conserva_el_resultado_tras_cerrar()
    {
        var codes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePostingAccountsAsync(andina, codes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var date = new DateOnly(2090, 11, 20);
        using var opened = await andina.PostAsJsonAsync("/api/v1/accounting/periods", new { year = date.Year, month = date.Month }, Ct);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        var period = (await opened.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
        using var confirmed = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(customer.Id, date, $"sales-return:{Guid.NewGuid():D}", warehouse.Id,
                [new SaleLineRequest(product.Id, 4m)]), Ct);
        Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync(Ct));
        var sale = (await confirmed.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var lineId = Assert.Single(sale.Lines).Id;
        var path = $"/api/v1/sales/{sale.Id}/returns";
        var request = new ReturnSaleRequest(Guid.CreateVersion7(), date, "Reintegro parcial", true,
            [new ReturnSaleLineRequest(lineId, 2m)]);

        using var returned = await andina.PostAsJsonAsync(path, request, Ct);
        Assert.True(returned.IsSuccessStatusCode, await returned.Content.ReadAsStringAsync(Ct));
        var correction = (await returned.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!;
        Assert.Equal(10m, correction.CreditNote.Total);
        Assert.Equal(6m, correction.StockCost);
        Assert.False(correction.AlreadyProcessed);
        Assert.Equal(lineId, Assert.Single(correction.Lines).SaleLineId);
        var journal = (await andina.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{correction.JournalEntryId}", Ct))!;
        Assert.Equal(sale.JournalEntryId, journal.SourceDocumentId);
        Assert.Equal(16m, journal.TotalDebit);
        Assert.Equal(16m, journal.TotalCredit);
        var kardex = (await andina.GetFromJsonAsync<KardexResponse>($"/api/v1/products/{product.Id}/kardex", Ct))!;
        Assert.Equal(8m, kardex.QuantityOnHand);

        using var exceeds = await andina.PostAsJsonAsync(path, request with
        {
            CorrectionId = Guid.CreateVersion7(),
            Lines = [new ReturnSaleLineRequest(lineId, 3m)],
        }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, exceeds.StatusCode);
        using var closed = await andina.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/close", new { reason = "Cierre de prueba" }, Ct);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        using var repeated = await andina.PostAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        var retry = (await repeated.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!;
        Assert.True(retry.AlreadyProcessed);
        Assert.Equal(correction.StockMovementId, retry.StockMovementId);
        Assert.Equal(correction.JournalEntryId, retry.JournalEntryId);
        Assert.Equal(correction.CreditNote, retry.CreditNote);
    }

    [Fact]
    public async Task Devolucion_de_servicio_redondeada_a_cero_se_guarda_y_reintenta_sin_asiento()
    {
        var codes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePostingAccountsAsync(andina, codes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var sku = $"S-{Guid.NewGuid():N}"[..18];
        using var created = await andina.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest(sku, "Servicio de centavos", "Service", product.UnitId, 0.005m, "ZeroRated"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var service = (await created.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        var date = new DateOnly(2089, 5, 10);
        using var periodResponse = await andina.PostAsJsonAsync("/api/v1/accounting/periods", new { year = date.Year, month = date.Month }, Ct);
        Assert.Equal(HttpStatusCode.Created, periodResponse.StatusCode);
        var period = (await periodResponse.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
        using var confirmed = await andina.PostAsJsonAsync("/api/v1/sales/confirm",
            new ConfirmSaleRequest(customer.Id, date, $"sales-zero:{Guid.NewGuid():D}", warehouse.Id,
                [new SaleLineRequest(service.Id, 4m)]), Ct);
        Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync(Ct));
        var sale = (await confirmed.Content.ReadFromJsonAsync<SaleResponse>(Ct))!;
        var path = $"/api/v1/sales/{sale.Id}/returns";
        var first = new ReturnSaleRequest(Guid.CreateVersion7(), date, "Primera devolución", true,
            [new ReturnSaleLineRequest(Assert.Single(sale.Lines).Id, 1m)]);
        using var firstResponse = await andina.PostAsJsonAsync(path, first, Ct);
        Assert.True(firstResponse.IsSuccessStatusCode, await firstResponse.Content.ReadAsStringAsync(Ct));
        Assert.NotNull((await firstResponse.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!.JournalEntryId);

        var second = first with { CorrectionId = Guid.CreateVersion7(), Reason = "Segunda devolución" };
        using var response = await andina.PostAsJsonAsync(path, second, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var correction = (await response.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!;
        Assert.Null(correction.StockMovementId);
        Assert.Null(correction.JournalEntryId);
        Assert.Equal(0m, correction.CreditNote.Total);
        Assert.Equal(1m, Assert.Single(correction.Lines).Quantity);

        using var closed = await andina.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/close", new { reason = "Cierre de prueba" }, Ct);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        using var repeated = await andina.PostAsJsonAsync(path, second, Ct);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        var retry = (await repeated.Content.ReadFromJsonAsync<SaleReturnResponse>(Ct))!;
        Assert.True(retry.AlreadyProcessed);
        Assert.Equal(correction.CreditNote, retry.CreditNote);
        Assert.Null(retry.JournalEntryId);
    }

    [Fact]
    public async Task Reporte_de_ventas_filtra_por_fecha_y_pagina_en_servidor()
    {
        var postingCodes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePeriodAsync(andina, 2063, 11);
        await CreatePostingAccountsAsync(andina, postingCodes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);

        var firstRequest = new ConfirmSaleRequest(customer.Id, new DateOnly(2063, 11, 20),
            $"sales-report-first:{Guid.NewGuid():D}", warehouse.Id, [new SaleLineRequest(product.Id, 1m)]);
        var secondRequest = new ConfirmSaleRequest(customer.Id, new DateOnly(2063, 11, 21),
            $"sales-report-second:{Guid.NewGuid():D}", warehouse.Id, [new SaleLineRequest(product.Id, 2m)]);

        Assert.Equal(HttpStatusCode.OK, (await andina.PostAsJsonAsync("/api/v1/sales/confirm", firstRequest, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await andina.PostAsJsonAsync("/api/v1/sales/confirm", secondRequest, Ct)).StatusCode);

        var oneDay = await andina.GetFromJsonAsync<SalesReportResponse>(
            "/api/v1/sales/report?from=2063-11-20&to=2063-11-20&page=1&pageSize=20", Ct);
        Assert.Equal(new DateOnly(2063, 11, 20), oneDay!.From);
        Assert.Equal(1, oneDay.Summary.Count);
        Assert.Equal(5m, oneDay.Summary.Total);
        Assert.Equal(1, oneDay.Items.TotalCount);
        Assert.Equal(new DateOnly(2063, 11, 20), Assert.Single(oneDay.Items.Items).SaleDate);

        var paged = await andina.GetFromJsonAsync<SalesReportResponse>(
            "/api/v1/sales/report?from=2063-11-20&to=2063-11-21&page=1&pageSize=1", Ct);
        Assert.Equal(2, paged!.Summary.Count);
        Assert.Equal(15m, paged.Summary.Total);
        Assert.Equal(2, paged.Items.TotalCount);
        Assert.Single(paged.Items.Items);
        Assert.Equal(1, paged.Items.PageSize);

        using var invalid = await andina.GetAsync(
            "/api/v1/sales/report?from=2063-11-22&to=2063-11-20&page=1&pageSize=20", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal("sales_report_range_invalid", problem!["code"].GetString());
    }

    [Fact]
    public async Task Confirmar_sin_configuracion_contable_rechaza_antes_de_mover_inventario()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await RemoveConfiguredPostingAccountsAsync(andina);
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
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePostingAccountsAsync(andina, postingCodes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var issuer = await GetDefaultIssuerAsync(andina);
        var idempotencyKey = $"sales-rollback:{Guid.NewGuid():D}";
        var request = new ConfirmSaleRequest(customer.Id, await FindMissingAccountingPeriodDateAsync(api),
            idempotencyKey, warehouse.Id, [new SaleLineRequest(product.Id, 2m)],
            issuer.EstablishmentId, issuer.EmissionPointId, SimulateElectronicInvoice: true);

        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var sales = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        var sequences = sales.InvoiceSequences.AsNoTracking()
            .OrderBy(sequence => sequence.EstablishmentId)
            .ThenBy(sequence => sequence.EmissionPointId)
            .ThenBy(sequence => sequence.DocumentTypeCode)
            .Select(sequence => new { sequence.EstablishmentId, sequence.EmissionPointId, sequence.DocumentTypeCode, sequence.LastNumber });
        var sequencesBefore = await sales.InTenantTransactionAsync(token => sequences.ToListAsync(token), Ct);

        using var response = await andina.PostAsJsonAsync("/api/v1/sales/confirm", request, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal("period_not_found", problem!["code"].GetString());
        var stock = await andina.GetFromJsonAsync<StockReportResponse>(
            $"/api/v1/stock?search={product.Sku}&warehouseId={warehouse.Id:D}", Ct);
        Assert.Equal(10m, Assert.Single(stock!.Items.Items).QuantityOnHand);

        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var accounting = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();
        Assert.Equal(0, await sales.InTenantTransactionAsync(
            token => sales.Sales.CountAsync(sale => sale.IdempotencyKey == idempotencyKey, token), Ct));
        Assert.Equal(0, await inventory.InTenantTransactionAsync(
            token => inventory.InventoryMovements.CountAsync(movement => movement.IdempotencyKey == idempotencyKey, token), Ct));
        Assert.Equal(0, await accounting.InTenantTransactionAsync(
            token => accounting.JournalEntries.CountAsync(entry => entry.IdempotencyKey == idempotencyKey, token), Ct));
        var sequencesAfter = await sales.InTenantTransactionAsync(token => sequences.ToListAsync(token), Ct);
        Assert.Equal(sequencesBefore, sequencesAfter);
    }

    private async Task<DateOnly> FindMissingAccountingPeriodDateAsync(ErpApiFactory api)
    {
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var accounting = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();
        return await accounting.InTenantTransactionAsync(async token =>
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                // Años 2068-2073: ninguna prueba crea períodos en ellos, así la fecha sigue sin período.
                var candidate = new DateOnly(Random.Shared.Next(2068, 2074), Random.Shared.Next(1, 13), 1);
                var exists = await accounting.AccountingPeriods.AnyAsync(period =>
                    period.StartDate <= candidate && period.EndDate >= candidate, token);
                if (!exists)
                {
                    return candidate;
                }
            }

            throw new InvalidOperationException("No se encontró una fecha sin período contable para la prueba.");
        }, Ct);
    }

    [Fact]
    public async Task Dos_confirmaciones_simultaneas_generan_secuenciales_distintos_y_xml_valido()
    {
        var codes = CreatePostingAccountCodes();
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreatePostingAccountsAsync(andina, codes);
        var (product, warehouse) = await CreateStockedProductAsync(api, andina);
        var customer = await CreateCustomerAsync(andina);
        var issuer = await GetDefaultIssuerAsync(andina);
        var year = Interlocked.Increment(ref _invoicePeriodYear);
        await CreatePeriodAsync(andina, year, 1);
        var date = new DateOnly(year, 1, 15);
        var requests = Enumerable.Range(0, 2).Select(index => new ConfirmSaleRequest(customer.Id, date,
            $"sales-sri-race:{Guid.NewGuid():D}", warehouse.Id,
            [new SaleLineRequest(product.Id, 1m)], issuer.EstablishmentId, issuer.EmissionPointId,
            SimulateElectronicInvoice: true)).ToArray();

        var responses = await Task.WhenAll(requests.Select(request => andina.PostAsJsonAsync(
            "/api/v1/sales/confirm", request, Ct)));
        var sales = new List<SaleResponse>();
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            sales.Add((await response.Content.ReadFromJsonAsync<SaleResponse>(Ct))!);
            response.Dispose();
        }

        Assert.Equal(new long?[] { 1, 2 }, sales.Select(sale => sale.InvoiceSequential).Order().ToArray());
        Assert.Equal(2, sales.Select(sale => sale.AccessKey).Distinct().Count());
        Assert.All(sales, sale =>
        {
            Assert.Equal("SimulatedAuthorized", sale.ElectronicStatus);
            Assert.Equal(49, sale.AccessKey!.Length);
            Assert.Equal("001", sale.EstablishmentCode);
            Assert.Equal("001", sale.EmissionPointCode);
        });

        var simulated = await andina.GetFromJsonAsync<PagedResult<SimulatedInvoiceSummary>>(
            "/api/v1/sales/simulated-invoices?page=1&pageSize=100", Ct);
        Assert.All(sales, sale => Assert.Contains(simulated!.Items, item => item.SaleId == sale.Id
            && item.AccessKey == sale.AccessKey && item.SchemaVersion == "2.1.0"));
        var detail = await andina.GetFromJsonAsync<SimulatedInvoiceDetail>(
            $"/api/v1/sales/{sales[0].Id:D}/simulated-invoice", Ct);
        Assert.Equal(sales[0].Number, detail!.SaleNumber);
        Assert.Contains("<factura id=\"comprobante\"", detail.Xml, StringComparison.Ordinal);
        using (var missing = await andina.GetAsync($"/api/v1/sales/{Guid.NewGuid():D}/simulated-invoice", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        await using var tenantScope = api.Services.CreateAsyncScope();
        var tenantSession = tenantScope.ServiceProvider.GetRequiredService<TenantSession>();
        tenantSession.ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var salesDb = tenantScope.ServiceProvider.GetRequiredService<SalesDbContext>();
        var saleIds = sales.Select(sale => sale.Id).ToArray();
        var invoiceXml = await salesDb.InTenantTransactionAsync(async token =>
            await salesDb.Sales.AsNoTracking().Where(sale => saleIds.Contains(sale.Id))
                .Select(sale => sale.InvoiceXml).ToListAsync(token), Ct);
        Assert.All(invoiceXml, xml => Assert.Contains("<factura id=\"comprobante\" version=\"2.1.0\"", xml));
        var counter = await salesDb.InTenantTransactionAsync(token => salesDb.InvoiceSequences.SingleAsync(
            sequence => sequence.TenantId == DevelopmentSeeder.TenantAndinaId, token), Ct);
        Assert.Equal(2, counter.LastNumber);

        await using var foreignScope = api.Services.CreateAsyncScope();
        foreignScope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantPacificoId, []);
        var foreignSalesDb = foreignScope.ServiceProvider.GetRequiredService<SalesDbContext>();
        Assert.Equal(0, await foreignSalesDb.InTenantTransactionAsync(
            token => foreignSalesDb.InvoiceSequences.IgnoreQueryFilters()
                .CountAsync(sequence => sequence.TenantId == DevelopmentSeeder.TenantAndinaId, token), Ct));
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
        await using var api = new ErpApiFactory(db);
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
        await using var api = new ErpApiFactory(db);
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

    private static async Task AssertNoOrderSaleOrMovementAsync(ErpApiFactory api, Guid customerId,
        IReadOnlyCollection<Guid> expectedSaleIds)
    {
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>()
            .ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var sales = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var saleCount = await sales.InTenantTransactionAsync(
            token => sales.Sales.CountAsync(sale => sale.CustomerId == customerId, token), Ct);
        Assert.Equal(expectedSaleIds.Count, saleCount);

        var movementKeys = expectedSaleIds.Select(id => $"sales:invoice:{id:D}").ToArray();
        var movementCount = movementKeys.Length == 0 ? 0 : await inventory.InTenantTransactionAsync(
            token => inventory.InventoryMovements.CountAsync(movement => movementKeys.Contains(movement.IdempotencyKey), token), Ct);
        Assert.Equal(expectedSaleIds.Count, movementCount);
    }

    private static async Task<(Guid EstablishmentId, Guid EmissionPointId)> GetDefaultIssuerAsync(HttpClient client)
    {
        var taxpayers = await client.GetFromJsonAsync<List<TaxpayerResponse>>("/api/v1/tenant/taxpayers", Ct);
        var establishment = taxpayers!.SelectMany(taxpayer => taxpayer.Establishments)
            .First(item => item.IsActive);
        var emissionPoint = establishment.EmissionPoints.First(item => item.IsActive);
        return (establishment.Id, emissionPoint.Id);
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

    private static async Task<CustomerResponse> CreateCustomerAsync(HttpClient client, string? ruc = null)
    {
        var digits = new int[10];
        digits[0] = 1;
        digits[1] = 7;
        digits[2] = Random.Shared.Next(0, 6);
        for (var index = 3; index < 9; index++)
            digits[index] = Random.Shared.Next(0, 10);
        var sum = 0;
        for (var index = 0; index < 9; index++)
        {
            var weighted = digits[index] * (index % 2 == 0 ? 2 : 1);
            sum += weighted > 9 ? weighted - 9 : weighted;
        }
        digits[9] = (10 - sum % 10) % 10;
        var number = string.Concat(digits);
        using var response = await client.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest(ruc is null ? "05" : "04", ruc ?? number, "Cliente de venta", null, null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!;
    }

    private static PostingAccountCodes CreatePostingAccountCodes()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        return new PostingAccountCodes($"CASH-{suffix}", $"REV-{suffix}", $"INV-{suffix}",
            $"COGS-{suffix}", $"VAT-{suffix}", $"AR-{suffix}");
    }

    private static async Task CreatePostingAccountsAsync(HttpClient client, PostingAccountCodes codes)
    {
        await CreatePostingAccountAsync(client, codes.Cash, "Caja de prueba", "Asset", "Debit");
        await CreatePostingAccountAsync(client, codes.Revenue, "Ventas de prueba", "Income", "Credit");
        await CreatePostingAccountAsync(client, codes.Inventory, "Inventario de prueba", "Asset", "Debit");
        await CreatePostingAccountAsync(client, codes.CostOfGoodsSold, "Costo de ventas de prueba", "Expense", "Debit");
        await CreatePostingAccountAsync(client, codes.VatPayable, "IVA por pagar de prueba", "Liability", "Credit");
        await CreatePostingAccountAsync(client, codes.Receivable, "Cuentas por cobrar de prueba", "Asset", "Debit");
        await AssignPostingAccountAsync(client, "Cash", codes.Cash);
        await AssignPostingAccountAsync(client, "Revenue", codes.Revenue);
        await AssignPostingAccountAsync(client, "Inventory", codes.Inventory);
        await AssignPostingAccountAsync(client, "CostOfGoodsSold", codes.CostOfGoodsSold);
        await AssignPostingAccountAsync(client, "VatPayable", codes.VatPayable);
        await AssignPostingAccountAsync(client, "AccountsReceivable", codes.Receivable);
    }

    private static async Task RemoveConfiguredPostingAccountsAsync(HttpClient client)
    {
        var mappings = await client.GetFromJsonAsync<IReadOnlyList<PostingAccountResponse>>(
            "/api/v1/accounting/posting-accounts", Ct);
        foreach (var mapping in mappings!.Where(mapping => mapping.AccountId is not null))
        {
            using var response = await client.DeleteAsync(
                $"/api/v1/accounting/posting-accounts/{mapping.Function}", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    private static async Task AssignPostingAccountAsync(HttpClient client, string function, string accountCode)
    {
        using var response = await client.PutAsJsonAsync($"/api/v1/accounting/posting-accounts/{function}",
            new { accountCode }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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
        string VatPayable,
        string Receivable);
}
