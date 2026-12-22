using System.Net;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class SalesFrontendTests
{
    private static readonly Guid ProductId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid MainWarehouseId = Guid.NewGuid();
    private static readonly Guid SecondaryWarehouseId = Guid.NewGuid();
    private static readonly Guid ProformaId = Guid.NewGuid();
    private static readonly Guid OrderId = Guid.NewGuid();
    private static readonly Guid OrderLineId = Guid.NewGuid();

    private static readonly ProductItem Product = new(ProductId, "CUAD-001", "Cuaderno", "Product",
        Guid.NewGuid(), "UND", "Unidad", 5m, true, "ZeroRated", null, null, null, null, 3m, true, null);
    private static readonly CustomerItem Customer = new(CustomerId, "05", "1234567890", "Cliente",
        null, null, null, true, null);
    private static readonly List<WarehouseItem> Warehouses =
    [
        new(MainWarehouseId, "MAIN", "Principal", true, true),
        new(SecondaryWarehouseId, "SECOND", "Secundaria", false, true),
        new(Guid.NewGuid(), "INACTIVE", "Inactiva", false, false),
    ];

    [Fact]
    public async Task Inicializa_catalogos_historico_y_paginacion()
    {
        var (vm, requests) = CreateViewModel(
            ["sales.invoices.read", "sales.invoices.issue"], out _);
        await WaitForIdleAsync(vm);

        Assert.True(vm.CanConfirm);
        Assert.True(vm.CanRead);
        Assert.Equal(ProductId, Assert.Single(vm.Products).Id);
        Assert.Equal(CustomerId, Assert.Single(vm.Customers).Id);
        Assert.Equal("Cliente (Cédula 1234567890)", Customer.Display);
        Assert.Equal(2, vm.Warehouses.Count);
        Assert.Equal(MainWarehouseId, vm.SelectedWarehouse!.Id);
        Assert.Equal(3, vm.SalesTotalPages);
        Assert.Equal("Página 1 de 3", vm.SalesPageLabel);
        Assert.False(vm.CanGoPrevious);
        Assert.True(vm.CanGoNext);
        Assert.Single(vm.Sales);

        await vm.NextSalesPageCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.SalesPage);
        Assert.True(vm.CanGoPrevious);
        Assert.Contains(requests, request =>
            request.RequestUri!.PathAndQuery == "/api/v1/sales?page=2&pageSize=20");

        await vm.NextSalesPageCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.SalesPage);
        Assert.False(vm.CanGoNext);
        await vm.NextSalesPageCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.SalesPage);

        await vm.PreviousSalesPageCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.SalesPage);
    }

    [Fact]
    public async Task SalesApi_busca_ventas_con_el_texto_codificado()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page<SaleResponse>([], 0)));
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        await api.ListSalesAsync(2, 10, " V-001 ", TestContext.Current.CancellationToken);

        Assert.Equal("/api/v1/sales?page=2&pageSize=10&search=V-001",
            Assert.Single(requests).RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task SalesApi_filtra_historial_por_cliente_y_estado()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page<SaleResponse>([], 0)));
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        await api.ListSalesAsync(1, 20, null, CustomerId, "Confirmed", TestContext.Current.CancellationToken);

        Assert.Equal($"/api/v1/sales?page=1&pageSize=20&customerId={CustomerId:D}&status=Confirmed",
            Assert.Single(requests).RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task SalesApi_lista_y_consulta_facturas_solo_de_simulacion()
    {
        var saleId = Guid.NewGuid();
        const string xml = "<factura />";
        var summary = new SimulatedInvoiceSummary(saleId, "V-001", "Cliente Ficticio",
            new DateOnly(2026, 12, 21), 17.25m, "SimulatedAuthorized", 1,
            "1234567890123456789012345678901234567890123456789", "001", "001", "2.1.0");
        var detail = new SimulatedInvoiceDetail(summary.SaleId, summary.SaleNumber, summary.CustomerName,
            summary.IssueDate, summary.Total, summary.ElectronicStatus, summary.InvoiceSequential,
            summary.AccessKey, summary.EstablishmentCode, summary.EmissionPointCode, summary.SchemaVersion, xml);
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return request.RequestUri!.AbsolutePath.EndsWith("/simulated-invoices", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page([summary], 1)))
                : Json(HttpStatusCode.OK, JsonSerializer.Serialize(detail));
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        var page = await api.ListSimulatedInvoicesAsync(2, 20, TestContext.Current.CancellationToken);
        var loaded = await api.GetSimulatedInvoiceAsync(saleId, TestContext.Current.CancellationToken);

        Assert.Equal(summary, Assert.Single(page.Items));
        Assert.Equal(xml, loaded.Xml);
        Assert.Equal("Autorización simulada; sin envío al SRI", loaded.ElectronicStatusLabel);
        Assert.Equal("/api/v1/sales/simulated-invoices?page=2&pageSize=20", requests[0].RequestUri!.PathAndQuery);
        Assert.Equal($"/api/v1/sales/{saleId:D}/simulated-invoice", requests[1].RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task SalesApi_consulta_estado_de_cuenta_del_cliente()
    {
        var requests = new List<HttpRequestMessage>();
        var statement = new CustomerStatement(CustomerId, Customer.Name, 12m, 12m,
            new ReceivablesAging(0m, 12m, 0m, 0m, 0m), []);
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(statement));
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        var result = await api.GetCustomerStatementAsync(CustomerId, TestContext.Current.CancellationToken);

        Assert.Equal(statement.CustomerId, result.CustomerId);
        Assert.Equal(statement.Outstanding, result.Outstanding);
        Assert.Equal(statement.Aging, result.Aging);
        Assert.Equal($"/api/v1/sales/customers/{CustomerId:D}/statement",
            Assert.Single(requests).RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task SalesApi_expone_rutas_de_proformas_pedidos_y_entregas()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/v1/sales/proformas" && request.Method == HttpMethod.Post)
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleProforma()));
            if (path == "/api/v1/sales/proformas" && request.Method == HttpMethod.Get)
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page([SampleProformaListItem()], 1)));
            if (path.StartsWith("/api/v1/sales/proformas/", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleProforma()));
            if (path == "/api/v1/sales/orders")
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page([SampleOrderListItem()], 1)));
            if (path.EndsWith("/deliveries", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleDelivery()));
            if (path.StartsWith("/api/v1/sales/orders/", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleOrder()));
            return Json(HttpStatusCode.NotFound, "{}");
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));
        var ct = TestContext.Current.CancellationToken;

        await api.CreateProformaAsync(new CreateProformaRequest(CustomerId, DateOnly.FromDateTime(DateTime.Today),
            [new ProformaLineRequest(ProductId, 2m, 1m)]), ct);
        await api.ListProformasAsync(1, 50, ct);
        await api.GetProformaAsync(ProformaId, ct);
        await api.ConvertProformaAsync(ProformaId, new ConvertProformaRequest(true, DateOnly.FromDateTime(DateTime.Today)), ct);
        await api.ListOrdersAsync(1, 50, ct);
        await api.GetOrderAsync(OrderId, ct);
        await api.ReviewOrderAsync(OrderId, true, "Revisado", ct);
        await api.ReviewOrderAsync(OrderId, false, "No autorizado", ct);
        await api.ConfirmDeliveryAsync(OrderId, new ConfirmSalesOrderDeliveryRequest("delivery-key",
            MainWarehouseId, DateOnly.FromDateTime(DateTime.Today), [new DeliveryLineRequest(OrderLineId, 1m)]), ct);
        await api.CloseOrderAsync(OrderId, "Cierre solicitado", ct);

        Assert.Collection(requests,
            request => Assert.Equal((HttpMethod.Post, "/api/v1/sales/proformas"), (request.Method, request.RequestUri!.PathAndQuery)),
            request => Assert.Equal("/api/v1/sales/proformas?page=1&pageSize=50", request.RequestUri!.PathAndQuery),
            request => Assert.Equal($"/api/v1/sales/proformas/{ProformaId:D}", request.RequestUri!.AbsolutePath),
            request => Assert.Equal($"/api/v1/sales/proformas/{ProformaId:D}/convert", request.RequestUri!.AbsolutePath),
            request => Assert.Equal("/api/v1/sales/orders?page=1&pageSize=50", request.RequestUri!.PathAndQuery),
            request => Assert.Equal($"/api/v1/sales/orders/{OrderId:D}", request.RequestUri!.AbsolutePath),
            request => Assert.Equal($"/api/v1/sales/orders/{OrderId:D}/approve", request.RequestUri!.AbsolutePath),
            request => Assert.Equal($"/api/v1/sales/orders/{OrderId:D}/reject", request.RequestUri!.AbsolutePath),
            request => Assert.Equal($"/api/v1/sales/orders/{OrderId:D}/deliveries", request.RequestUri!.AbsolutePath),
            request => Assert.Equal($"/api/v1/sales/orders/{OrderId:D}/close", request.RequestUri!.AbsolutePath));
    }

    [Fact]
    public async Task Modelos_de_ventas_exponen_etiquetas_de_documento_y_linea()
    {
        var line = new SaleLineResponse(Guid.NewGuid(), ProductId, Product.Sku, "Servicio", 2m,
            5m, 1m, 15m, 1.35m, 10.35m);
        Assert.Contains($"descuento USD {1m:N2}", line.Display, StringComparison.Ordinal);
        Assert.Contains("IVA 15%", line.Display, StringComparison.Ordinal);

        var sale = ConfirmedSale();
        Assert.True(sale.CanBeCorrected);
        Assert.Equal("Contado", sale.PaymentLabel);
        Assert.Equal("Sin factura electrónica", sale.ElectronicStatusLabel);
        Assert.Equal("Factura generada (simulación)", (sale with { ElectronicStatus = "SimulatedGenerated" }).ElectronicStatusLabel);
        Assert.Equal("Firma simulada", (sale with { ElectronicStatus = "SimulatedSigned" }).ElectronicStatusLabel);
        Assert.Equal("Autorización simulada; sin envío al SRI",
            (sale with { ElectronicStatus = "SimulatedAuthorized" }).ElectronicStatusLabel);
        Assert.Equal("Otro", (sale with { Status = "Draft", ElectronicStatus = "Otro" }).ElectronicStatusLabel);
        Assert.False((sale with { Status = "Draft" }).CanBeCorrected);
        Assert.False((sale with { ElectronicStatus = "SimulatedSigned" }).CanBeCorrected);
        Assert.Equal("Crédito, vence 03/12/2026",
            (sale with { IsCredit = true, DueDate = new DateOnly(2026, 12, 3) }).PaymentLabel);

        var receivable = new ReceivableItem(Guid.NewGuid(), "V-001", new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 3), 10m, 0, "Pendiente");
        Assert.Contains("V-001", receivable.Display, StringComparison.Ordinal);

        var report = new SalesReportItem(sale.Id, sale.Number, sale.CustomerName, sale.SaleDate,
            "Confirmed", sale.Subtotal, sale.TaxTotal, sale.Total);
        Assert.Equal("Confirmada", report.StatusLabel);
        Assert.Equal("Borrador", (report with { Status = "Draft" }).StatusLabel);
        Assert.Equal("Otro", (report with { Status = "Otro" }).StatusLabel);
        Assert.Contains("USD", report.TotalLabel, StringComparison.Ordinal);
        Assert.Contains("USD", new SalesReportSummary(1, 5m, 0m, 5m).TotalLabel, StringComparison.Ordinal);

        Assert.Equal("Activo", Customer.Status);
        Assert.Equal("Inactivo", (Customer with { IsActive = false }).Status);
        Assert.Contains("Cliente", Customer.Display, StringComparison.Ordinal);
        Assert.Equal(new SaveCustomer("05", "1234567890", "Cliente", null, null, null).Name, Customer.Name);
    }

    [Fact]
    public async Task SalesApi_consulta_reporte_detalle_y_clientes_filtrados()
    {
        var sale = ConfirmedSale();
        var customerPage = Page(new[] { Customer }, 1);
        var report = new SalesReport(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3),
            new SalesReportSummary(1, 5m, 0m, 5m), Page(new[]
            {
                new SalesReportItem(sale.Id, sale.Number, sale.CustomerName, sale.SaleDate,
                    sale.Status, sale.Subtotal, sale.TaxTotal, sale.Total),
            }, 1));
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/v1/sales/report")
            {
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(report));
            }

            if (path == $"/api/v1/sales/{sale.Id:D}")
            {
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(sale));
            }

            return path == "/api/v1/customers"
                ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(customerPage))
                : Json(HttpStatusCode.NotFound, "{}");
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        var actualReport = await api.GetReportAsync(report.From, report.To, 1, 20, TestContext.Current.CancellationToken);
        Assert.Equal(report.From, actualReport.From);
        Assert.Equal(report.To, actualReport.To);
        Assert.Equal(report.Summary, actualReport.Summary);
        Assert.Equal(report.Items.TotalCount, actualReport.Items.TotalCount);
        Assert.Equal(sale.Id, Assert.Single(actualReport.Items.Items).Id);
        Assert.Equal(sale.Id, (await api.GetAsync(sale.Id, TestContext.Current.CancellationToken)).Id);
        Assert.Equal(Customer.Id, Assert.Single((await api.ListCustomersAsync(2, 10, " Ana ", true,
            TestContext.Current.CancellationToken)).Items).Id);
        Assert.Contains("/api/v1/sales/report?from=2026-12-01&to=2026-12-03&page=1&pageSize=20",
            requests.Select(request => request.RequestUri!.PathAndQuery));
        Assert.Contains("/api/v1/customers?page=2&pageSize=10&search=Ana&isActive=true",
            requests.Select(request => request.RequestUri!.PathAndQuery));
    }

    [Theory]
    [InlineData(false, "false")]
    [InlineData(true, "true")]
    public async Task SalesApi_filtra_clientes_activos_segun_estado(bool isActive, string expected)
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page<CustomerItem>([], 0)));
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        await api.ListCustomersAsync(1, 20, null, isActive, TestContext.Current.CancellationToken);

        Assert.Equal($"/api/v1/customers?page=1&pageSize=20&isActive={expected}",
            Assert.Single(requests).RequestUri!.PathAndQuery);
    }

    [Fact]
    public async Task SalesApi_crea_actualiza_y_cambia_estado_de_clientes()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(Customer));
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));
        var body = new SaveCustomer("05", "1234567890", "Cliente", null, null, null);

        await api.CreateCustomerAsync(body, TestContext.Current.CancellationToken);
        await api.UpdateCustomerAsync(CustomerId, body, TestContext.Current.CancellationToken);
        await api.SetCustomerStatusAsync(CustomerId, false, TestContext.Current.CancellationToken);

        Assert.Collection(requests,
            request => Assert.Equal((HttpMethod.Post, "/api/v1/customers"),
                (request.Method, request.RequestUri!.AbsolutePath)),
            request => Assert.Equal((HttpMethod.Put, $"/api/v1/customers/{CustomerId:D}"),
                (request.Method, request.RequestUri!.AbsolutePath)),
            request => Assert.Equal((HttpMethod.Patch, $"/api/v1/customers/{CustomerId:D}/status"),
                (request.Method, request.RequestUri!.AbsolutePath)));
    }

    [Fact]
    public async Task Lineas_de_borrador_suman_importe_y_permiten_quitarse()
    {
        var (vm, _) = CreateViewModel(["sales.invoices.issue"], out _);
        await WaitForIdleAsync(vm);
        vm.SelectedProduct = Product;
        vm.QuantityText = "2";
        vm.DiscountText = "1";

        vm.AddLineCommand.Execute(null);

        var line = Assert.Single(vm.DraftLines);
        Assert.Equal(9m, line.LineTotal);
        Assert.Equal(9m, vm.DraftTotal);
        Assert.Null(vm.SelectedProduct);
        vm.RemoveLineCommand.Execute(line);
        Assert.Empty(vm.DraftLines);
        Assert.Equal(0m, vm.DraftTotal);
    }

    [Fact]
    public async Task Lineas_de_borrador_validan_entradas_y_muestran_iva_de_producto_estandar()
    {
        var (vm, _) = CreateViewModel(["sales.invoices.issue"], out _);
        await WaitForIdleAsync(vm);

        vm.AddLineCommand.Execute(null);
        Assert.Equal("Seleccione un producto e ingrese cantidad y descuento válidos.", vm.ErrorMessage);
        vm.SelectedProduct = Product;
        vm.QuantityText = "cantidad";
        vm.AddLineCommand.Execute(null);
        Assert.Equal("Seleccione un producto e ingrese cantidad y descuento válidos.", vm.ErrorMessage);
        vm.QuantityText = "1";
        vm.DiscountText = "-1";
        vm.AddLineCommand.Execute(null);
        Assert.Equal("Seleccione un producto e ingrese cantidad y descuento válidos.", vm.ErrorMessage);

        var standardLine = new SalesDraftLine(Product with { VatTreatment = "Standard" }, 2m, 1m);
        Assert.Equal(15m, standardLine.TaxRate);
        Assert.Equal(1.35m, standardLine.Tax);
        Assert.Contains("IVA 15%", standardLine.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Historial_envia_busqueda_cliente_y_estado_seleccionados()
    {
        var (vm, requests) = CreateViewModel(["sales.invoices.read"], out _);
        await WaitForIdleAsync(vm);
        vm.SearchText = " V-TEST ";
        vm.SelectedCustomer = Customer;
        vm.SelectedStatus = "Confirmed";

        await vm.LoadSalesCommand.ExecuteAsync(null);

        Assert.Contains(requests, request => request.RequestUri!.PathAndQuery ==
            $"/api/v1/sales?page=1&pageSize=20&search=V-TEST&customerId={CustomerId:D}&status=Confirmed");
    }

    [Fact]
    public async Task Confirmar_varias_lineas_a_credito_valida_vencimiento_y_envia_detalle()
    {
        var (vm, requests) = CreateViewModel(
            ["sales.invoices.read", "sales.invoices.issue"], out _);
        await WaitForIdleAsync(vm);
        vm.SelectedCustomer = Customer;
        vm.SelectedWarehouse = Warehouses[0];
        vm.SelectedProduct = Product;
        vm.IsCredit = true;
        vm.DueDateText = "fecha inválida";
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("Ingrese un vencimiento válido para la venta a crédito.", vm.ErrorMessage);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);

        vm.IsCredit = false;
        vm.DiscountText = "descuento";
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("Ingrese un descuento válido no negativo.", vm.ErrorMessage);
        vm.DiscountText = "0";
        vm.IsCredit = true;
        vm.DueDateText = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("Ingrese un vencimiento válido para la venta a crédito.", vm.ErrorMessage);

        vm.DueDateText = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        vm.QuantityText = "2";
        vm.DiscountText = "1";
        vm.AddLineCommand.Execute(null);
        vm.SelectedProduct = Product;
        vm.QuantityText = "1";
        vm.DiscountText = "0";
        vm.AddLineCommand.Execute(null);
        await vm.ConfirmCommand.ExecuteAsync(null);

        var post = Assert.Single(requests, request => request.Method == HttpMethod.Post);
        using var body = JsonDocument.Parse(await post.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(body.RootElement.GetProperty("isCredit").GetBoolean());
        Assert.Equal(2, body.RootElement.GetProperty("lines").GetArrayLength());
        Assert.Equal(1m, body.RootElement.GetProperty("lines")[0].GetProperty("discount").GetDecimal());
        Assert.NotNull(body.RootElement.GetProperty("dueDate").GetString());
    }

    [Fact]
    public async Task Estado_de_cuenta_requiere_cliente_y_consulta_cartera_con_permiso()
    {
        var (vm, requests) = CreateViewModel(["sales.receivables.read"], out _);
        await WaitForIdleAsync(vm);
        Assert.True(vm.CanReadReceivables);
        await vm.LoadStatementCommand.ExecuteAsync(null);
        Assert.Equal("Seleccione un cliente para consultar su cartera.", vm.ErrorMessage);

        vm.SelectedCustomer = Customer;
        await vm.LoadStatementCommand.ExecuteAsync(null);

        Assert.Equal(Customer.Name, vm.Statement!.CustomerName);
        Assert.Contains(requests, request => request.RequestUri!.AbsolutePath ==
            $"/api/v1/sales/customers/{CustomerId:D}/statement");
    }

    [Fact]
    public async Task Proforma_se_crea_se_consulta_y_se_convierte_en_pedido_a_credito()
    {
        var permissions = new[]
        {
            "sales.proformas.read", "sales.proformas.write", "sales.orders.read", "sales.orders.write",
        };
        var (vm, requests) = CreateViewModel(permissions, out _);
        await WaitForIdleAsync(vm);
        Assert.True(vm.CanCreateSalesOrProformas);
        Assert.True(vm.CanConvertProformas);

        vm.SelectedCustomer = Customer;
        vm.SelectedProduct = Product;
        vm.QuantityText = "2";
        vm.DiscountText = "1";
        vm.AddLineCommand.Execute(null);
        vm.ProformaValidUntilText = DateTime.Today.AddDays(3).ToString("yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture);
        await vm.CreateProformaCommand.ExecuteAsync(null);

        Assert.Empty(vm.DraftLines);
        Assert.Contains("Proforma", vm.SuccessMessage);
        using (var request = JsonDocument.Parse(await Assert.Single(requests, item =>
                   item.Method == HttpMethod.Post && item.RequestUri!.AbsolutePath == "/api/v1/sales/proformas")
               .Content!.ReadAsStringAsync(TestContext.Current.CancellationToken)))
        {
            Assert.Equal(1m, request.RootElement.GetProperty("lines")[0].GetProperty("discount").GetDecimal());
        }

        var listItem = SampleProformaListItem();
        await vm.SelectProformaCommand.ExecuteAsync(listItem);
        Assert.Equal(ProformaId, vm.SelectedProforma!.Id);
        vm.IsCredit = true;
        vm.DueDateText = "fecha inválida";
        await vm.ConvertProformaCommand.ExecuteAsync(listItem);
        Assert.Equal("Ingrese un vencimiento válido para el pedido a crédito.", vm.ErrorMessage);

        vm.DueDateText = DateTime.Today.AddDays(7).ToString("yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture);
        await vm.ConvertProformaCommand.ExecuteAsync(listItem);
        Assert.Equal(OrderId, vm.SelectedOrder!.Id);
        Assert.Equal(OrderLineId, vm.SelectedOrderLine!.Id);
        Assert.Equal(2m, vm.SelectedOrderLine.PendingQuantity);
        Assert.Contains("Pedido creado", vm.SuccessMessage);
    }

    [Fact]
    public async Task Pedido_permite_aprobacion_entrega_parcial_y_cierre()
    {
        var permissions = new[]
        {
            "sales.orders.read", "sales.orders.approve", "sales.orders.deliver", "sales.orders.close",
        };
        var (vm, requests) = CreateViewModel(permissions, out _);
        await WaitForIdleAsync(vm);
        Assert.True(vm.CanReadOrders);
        Assert.True(vm.CanApproveOrders);
        Assert.True(vm.CanDeliverOrders);
        Assert.True(vm.CanCloseOrders);
        var listItem = SampleOrderListItem();

        await vm.SelectOrderCommand.ExecuteAsync(listItem);
        Assert.Equal(OrderId, vm.SelectedOrder!.Id);
        Assert.Equal("2", vm.DeliveryQuantityText);
        await vm.ApproveOrderCommand.ExecuteAsync(null);
        Assert.Equal("Pedido aprobado.", vm.SuccessMessage);
        await vm.RejectOrderCommand.ExecuteAsync(null);
        Assert.Equal("Pedido rechazado.", vm.SuccessMessage);

        vm.DeliveryQuantityText = "0";
        await vm.ConfirmOrderDeliveryCommand.ExecuteAsync(null);
        Assert.Contains("cantidad válida", vm.ErrorMessage);
        vm.DeliveryQuantityText = "1";
        await vm.ConfirmOrderDeliveryCommand.ExecuteAsync(null);
        Assert.Contains("Entrega confirmada", vm.SuccessMessage);
        Assert.Contains(requests, request => request.RequestUri!.AbsolutePath.EndsWith("/deliveries", StringComparison.Ordinal));

        vm.CloseOrderReason = "El cliente cancela el saldo";
        await vm.CloseOrderCommand.ExecuteAsync(null);
        Assert.Equal("Pedido cerrado; el saldo pendiente quedó cancelado con motivo.", vm.SuccessMessage);
        Assert.Contains(requests, request => request.RequestUri!.AbsolutePath.EndsWith("/close", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SalesApi_omite_busqueda_vacía(string? search)
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page<SaleResponse>([], 0)));
        });
        var api = new SalesApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        await api.ListSalesAsync(1, 20, search, TestContext.Current.CancellationToken);

        Assert.Equal("/api/v1/sales?page=1&pageSize=20", Assert.Single(requests).RequestUri!.PathAndQuery);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirmar_envia_cliente_producto_y_bodega_y_muestra_venta(bool fiscal)
    {
        var (vm, requests) = CreateViewModel(
            ["sales.invoices.read", "sales.invoices.issue"], out _);
        await WaitForIdleAsync(vm);
        vm.SelectedCustomer = Customer;
        vm.SelectedProduct = Product;
        vm.SelectedWarehouse = Warehouses[1];

        vm.CanSubmit = false;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
        vm.CanSubmit = true;
        if (fiscal)
        {
            vm.IncludeFiscalDocument = true;
            await vm.ConfirmCommand.ExecuteAsync(null);
            Assert.Contains("factura", vm.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
            var form = vm.FiscalForm;
            form.Date = new DateTime(2032, 3, 5);
            form.Emission = form.EmissionOptions[0];
            form.RelatedParty = form.RelatedPartyOptions[1];
            form.Establishment = "001";
            form.EmissionPoint = "002";
            form.Sequential = "000000015";
            form.Authorization = "1234567890";
            form.NotSubjectBase = 0m;
            form.ZeroRateBase = Product.Price;
            form.TaxedBase = 0m;
            form.Vat = 0m;
            form.PaymentMethodCodes = "01, 20";
        }
        await vm.ConfirmCommand.ExecuteAsync(null);

        var post = Assert.Single(requests, request => request.Method == HttpMethod.Post);
        Assert.Equal("/api/v1/sales/confirm", post.RequestUri!.AbsolutePath);
        using var requestBody = JsonDocument.Parse(await post.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(CustomerId, requestBody.RootElement.GetProperty("customerId").GetGuid());
        Assert.Equal(SecondaryWarehouseId, requestBody.RootElement.GetProperty("warehouseId").GetGuid());
        Assert.Equal(!fiscal, requestBody.RootElement.GetProperty("simulateElectronicInvoice").GetBoolean());
        var fiscalBody = requestBody.RootElement.GetProperty("fiscalDocument");
        if (fiscal)
        {
            Assert.Equal("2032-03-05", requestBody.RootElement.GetProperty("saleDate").GetString());
            Assert.Equal("01", fiscalBody.GetProperty("documentType").GetString());
            Assert.Equal("F", fiscalBody.GetProperty("emissionType").GetString());
            Assert.False(fiscalBody.GetProperty("relatedParty").GetBoolean());
            Assert.Equal("000000015", fiscalBody.GetProperty("sequential").GetString());
            Assert.Equal(["01", "20"], fiscalBody.GetProperty("paymentMethodCodes").EnumerateArray().Select(code => code.GetString()));
        }
        else
            Assert.Equal(JsonValueKind.Null, fiscalBody.ValueKind);
        Assert.False(vm.IncludeFiscalDocument);
        Assert.Null(vm.FiscalForm.Sequential);
        var line = Assert.Single(requestBody.RootElement.GetProperty("lines").EnumerateArray());
        Assert.Equal(ProductId, line.GetProperty("productId").GetGuid());
        Assert.Equal(1m, line.GetProperty("quantity").GetDecimal());
        Assert.Equal("Confirmed", vm.LastSale!.Status);
        Assert.Contains(vm.LastSale.Number, vm.SuccessMessage);
        Assert.Equal(1, vm.SalesPage);

        vm.ResetCommand.Execute(null);
        Assert.Null(vm.SelectedCustomer);
        Assert.Null(vm.SelectedProduct);
        Assert.Equal(MainWarehouseId, vm.SelectedWarehouse!.Id);
        Assert.Equal("1", vm.QuantityText);
        Assert.Null(vm.LastSale);
    }

    [Fact]
    public async Task Validaciones_y_error_del_servidor_se_muestran_sin_perder_el_reintento()
    {
        var (vm, requests) = CreateViewModel(
            ["sales.invoices.read", "sales.invoices.issue"], out _, failConfirmation: true);
        await WaitForIdleAsync(vm);

        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("Seleccione un cliente registrado.", vm.ErrorMessage);
        vm.SelectedCustomer = Customer;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("Seleccione un producto o servicio.", vm.ErrorMessage);
        vm.SelectedProduct = Product;
        vm.QuantityText = "0";
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("Ingrese una cantidad válida mayor que cero.", vm.ErrorMessage);
        vm.QuantityText = "1";
        vm.SelectedWarehouse = null;
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("Seleccione una bodega activa.", vm.ErrorMessage);

        vm.SelectedWarehouse = Warehouses[0];
        await vm.ConfirmCommand.ExecuteAsync(null);
        Assert.Equal("No se pudo confirmar la venta.", vm.ErrorMessage);
        Assert.True(vm.CanSubmit);
        Assert.Null(vm.LastSale);
        await vm.ConfirmCommand.ExecuteAsync(null);
        var retries = requests.Where(request => request.Method == HttpMethod.Post).ToArray();
        Assert.Equal(2, retries.Length);
        using var firstBody = JsonDocument.Parse(await retries[0].Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        using var retryBody = JsonDocument.Parse(await retries[1].Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(firstBody.RootElement.GetProperty("idempotencyKey").GetString(),
            retryBody.RootElement.GetProperty("idempotencyKey").GetString());
    }

    [Fact]
    public async Task Sin_permisos_no_muestra_ventas_ni_consulta_el_historial()
    {
        var (vm, requests) = CreateViewModel([], out _);
        await WaitForIdleAsync(vm);

        Assert.False(vm.CanConfirm);
        Assert.False(vm.CanRead);
        Assert.DoesNotContain(requests, request =>
            request.RequestUri!.PathAndQuery.StartsWith("/api/v1/sales?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Retenciones_recibidas_valida_guarda_y_muestra_un_reintento_una_sola_vez()
    {
        var (vm, requests) = CreateViewModel(["sales.invoices.read", "sales.invoices.issue"], out _);
        await WaitForIdleAsync(vm);
        var sale = Assert.Single(vm.Sales);
        await vm.OpenWithholdingsCommand.ExecuteAsync(sale);
        Assert.Equal(sale, vm.WithholdingSale);
        Assert.Empty(vm.ReceivedWithholdings);
        var path = $"/api/v1/sales/{sale.Id:D}/received-withholdings";

        await vm.RegisterWithholdingCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ErrorMessage);
        Assert.DoesNotContain(requests, req => req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == path);

        vm.WithholdingDate = new DateTime(2026, 12, 5);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            vm.WithholdingAuthorization = "1234567890";
            vm.WithholdingIncomeTax = 0.50m;
            await vm.RegisterWithholdingCommand.ExecuteAsync(null);
            Assert.Null(vm.ErrorMessage);
            Assert.Equal("Retención guardada.", vm.WithholdingMessage);
        }

        Assert.Equal(0.50m, Assert.Single(vm.ReceivedWithholdings).IncomeTax);
        var posts = requests.Where(req => req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == path).ToArray();
        Assert.Equal(2, posts.Length);
        var payload = await posts[0].Content!.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(payload);
        Assert.Equal("2026-12-05", json.RootElement.GetProperty("withholdingDate").GetString());
        Assert.Equal("1234567890", json.RootElement.GetProperty("authorization").GetString());
        Assert.Equal(0.50m, json.RootElement.GetProperty("incomeTax").GetDecimal());
        vm.CloseWithholdingsCommand.Execute(null);
        Assert.Null(vm.WithholdingSale);
    }

    [Fact]
    public async Task Consulta_propuesta_FEFO_y_series_disponibles_de_la_bodega()
    {
        var (vm, requests) = CreateViewModel(["sales.invoices.issue", "inventory.kardex.read"], out _);
        await WaitForIdleAsync(vm);
        Assert.False(vm.CanConsultStock);

        vm.SelectedProduct = Product with { TrackingMode = "Lot" };
        Assert.True(vm.CanConsultStock);
        vm.QuantityText = "abc";
        await vm.ConsultStockCommand.ExecuteAsync(null);
        Assert.Equal("Ingrese una cantidad válida para consultar los lotes.", vm.ErrorMessage);

        vm.QuantityText = "3";
        await vm.ConsultStockCommand.ExecuteAsync(null);
        Assert.Contains("L-01 × 2", vm.StockAvailability);
        Assert.Contains("Solo hay 2 disponibles", vm.StockAvailability);
        Assert.Contains(requests, request => request.RequestUri!.PathAndQuery.EndsWith(
            $"/fefo?warehouseId={MainWarehouseId:D}&quantity=3", StringComparison.Ordinal));

        vm.SelectedProduct = Product with { TrackingMode = "Serial" };
        Assert.Null(vm.StockAvailability);
        await vm.ConsultStockCommand.ExecuteAsync(null);
        Assert.Equal("Disponibles: SN-1, SN-2", vm.StockAvailability);
    }

    [Fact]
    public async Task Venta_serializada_exige_una_serie_por_unidad()
    {
        var (vm, requests) = CreateViewModel(["sales.invoices.issue"], out _);
        await WaitForIdleAsync(vm);
        vm.SelectedCustomer = Customer;
        vm.SelectedProduct = Product with { TrackingMode = "Serial" };
        vm.QuantityText = "2";
        vm.SerialNumbersText = "SN-1";

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("Ingrese un número de serie por unidad, con una serie por línea.", vm.ErrorMessage);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
        Assert.False(vm.CanConsultStock);
    }

    private static (SalesViewModel ViewModel, List<HttpRequestMessage> Requests) CreateViewModel(
        IReadOnlyList<string> permissions,
        out SessionState session,
        bool failConfirmation = false)
    {
        session = new SessionState();
        session.SignIn("sales@example.test");
        session.SelectTenant(Guid.NewGuid(), "Empresa de prueba");
        session.SetTenantDetails(permissions, ["sales", "inventory"]);
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            lock (requests)
            {
                requests.Add(request);
            }

            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/received-withholdings", StringComparison.Ordinal))
            {
                var item = new ReceivedWithholdingItem(CustomerId, Guid.Parse(path.Split('/')[4]), new DateOnly(2026, 12, 5),
                    "1234567890", 0.50m, 0m);
                return Json(HttpStatusCode.OK, request.Method == HttpMethod.Get ? "[]" : JsonSerializer.Serialize(item));
            }
            if (request.Method == HttpMethod.Post && path == "/api/v1/sales/confirm")
            {
                return failConfirmation
                    ? Json(HttpStatusCode.UnprocessableEntity, """{"detail":"No se pudo confirmar la venta."}""")
                    : Json(HttpStatusCode.OK, JsonSerializer.Serialize(ConfirmedSale()));
            }
            if (path.StartsWith("/api/v1/sales/customers/", StringComparison.Ordinal)
                && path.EndsWith("/statement", StringComparison.Ordinal))
            {
                var statement = new CustomerStatement(CustomerId, Customer.Name, 12m, 12m,
                    new ReceivablesAging(0m, 12m, 0m, 0m, 0m), []);
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(statement));
            }

            if (path.EndsWith("/fefo", StringComparison.Ordinal))
            {
                var proposal = new FefoProposal(2m, [new FefoAllocation("L-01", new DateOnly(2027, 1, 31), 2m)]);
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(proposal));
            }
            if (path.EndsWith("/serials", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                    new AvailableSerials([new KardexSerial("SN-1", 10m), new KardexSerial("SN-2", 10m)])));
            }

            if (path == "/api/v1/sales/proformas")
            {
                return request.Method == HttpMethod.Post
                    ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleProforma()))
                    : Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page([SampleProformaListItem()], 1)));
            }
            if (path.EndsWith("/convert", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleOrder()));
            if (path == "/api/v1/sales/orders")
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page([SampleOrderListItem()], 1)));
            if (path.EndsWith("/deliveries", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleDelivery()));
            if (path.StartsWith("/api/v1/sales/proformas/", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleProforma()));
            if (path.StartsWith("/api/v1/sales/orders/", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(SampleOrder()));

            return path switch
            {
                "/api/v1/products" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page([Product], 1))),
                "/api/v1/customers" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(Page([Customer], 1))),
                "/api/v1/warehouses" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(Warehouses)),
                "/api/v1/sales" => Json(HttpStatusCode.OK,
                    JsonSerializer.Serialize(Page([ConfirmedSale()], 41))),
                _ => Json(HttpStatusCode.NotFound, """{"detail":"Ruta de prueba no esperada."}"""),
            };
        });
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        return (new SalesViewModel(new SalesApi(api), new InventoryApi(api), session), requests);
    }

    private static PagedResult<T> Page<T>(IReadOnlyList<T> items, int totalCount) =>
        new(items, totalCount, 1, 20);

    private static ProformaListItem SampleProformaListItem() =>
        new(ProformaId, Customer.Name, DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today.AddDays(7)), "Vigente", 10m, null);

    private static ProformaResponse SampleProforma() =>
        new(ProformaId, CustomerId, Customer.Name, DateOnly.FromDateTime(DateTime.Today),
            DateOnly.FromDateTime(DateTime.Today.AddDays(7)), "Vigente", null, 10m, 0m, 10m,
            [new ProformaLineResponse(Guid.NewGuid(), ProductId, Product.Sku, Product.Name,
                2m, Product.Price, 1m, 0m, 9m, 0m, 9m)]);

    private static SalesOrderListItem SampleOrderListItem() =>
        new(OrderId, ProformaId, Customer.Name, DateOnly.FromDateTime(DateTime.Today),
            "PendienteAprobacion", 10m, 2m, false, null);

    private static SalesOrderResponse SampleOrder() =>
        new(OrderId, ProformaId, CustomerId, Customer.Name, DateOnly.FromDateTime(DateTime.Today),
            "PendienteAprobacion", false, null, 10m, null, null, null, null, null, null, null,
            [new SalesOrderLineResponse(OrderLineId, ProductId, Product.Sku, Product.Name, true,
                2m, 0m, 0m, 2m, Product.Price, 0m, 0m, 10m)], []);

    private static SalesOrderDeliveryResponse SampleDelivery() =>
        new(Guid.NewGuid(), "delivery-key", MainWarehouseId, DateOnly.FromDateTime(DateTime.Today),
            DateTimeOffset.UtcNow, null, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 5m,
            [new SalesOrderDeliveryLineResponse(OrderLineId, ProductId, Product.Sku, Product.Name,
                1m, Product.Price, 0m, 0m, 5m, 0m, 5m)]);

    private static SaleResponse ConfirmedSale() =>
        new(Guid.NewGuid(), "V-TEST", Customer.Name, CustomerId, new DateOnly(2026, 11, 28),
            "Confirmed", 5m, 0m, 5m, "NotRequested", null, Guid.NewGuid(), null, null, null, null, []);

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task WaitForIdleAsync(ViewModelBase viewModel)
    {
        for (var i = 0; i < 100 && viewModel.IsBusy; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
