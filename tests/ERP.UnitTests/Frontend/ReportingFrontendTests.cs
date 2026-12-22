using System.IO.Compression;
using System.Net;
using System.Text;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Reporting;
using ERP.Frontend.Modules.Reporting.ViewModels;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class ReportingFrontendTests
{
    private static readonly Guid ProductId = Guid.Parse("0195a000-0000-7000-8000-00000000c101");
    private static readonly Guid WarehouseId = Guid.Parse("0195a000-0000-7000-8000-00000000c102");
    private static readonly Guid SaleId = Guid.Parse("0195a000-0000-7000-8000-00000000c103");

    [Fact]
    public async Task Ats_muestra_bloqueos_y_documentos_de_la_empresa_para_el_mes_consultado()
    {
        var session = new SessionState();
        session.SignIn("reportes@example.test");
        session.SelectTenant(Guid.NewGuid(), "Empresa de prueba");
        var requests = new List<HttpRequestMessage>();
        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(request =>
            {
                requests.Add(request);
                return Json(HttpStatusCode.OK, """
                    {"from":"2026-09-01","through":"2026-09-30","canExport":false,
                      "issues":[{"code":"ats_catalog_rules_pending","severity":"error","message":"Reglas pendientes"}],
                      "documents":[{"kind":"purchase","documentId":"0195a000-0000-7000-8000-00000000c113",
                        "number":"C-001","date":"2026-09-20","total":30,"tax":null,"counterpartyAtsCode":"01",
                        "issues":[{"code":"ats_purchase_support_missing","severity":"error","message":"Falta sustento"}]}]}
                    """);
            }),
        };
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new AtsPreviewViewModel(new AtsApi(api)) { Period = new DateTimeOffset(2026, 9, 20, 0, 0, 0, TimeSpan.Zero) };

        await vm.LoadCommand.ExecuteAsync(null);
        var request = Assert.Single(requests);
        Assert.Equal("/api/v1/reporting/ats/preview?year=2026&month=9", request.RequestUri!.PathAndQuery);
        Assert.Equal(session.TenantId.ToString(), Assert.Single(request.Headers.GetValues(SessionHeadersHandler.TenantHeader)));
        var preview = Assert.IsType<AtsPreview>(vm.Preview);
        Assert.True(preview.HasExportBlock);
        Assert.Equal("ats_catalog_rules_pending", Assert.Single(preview.Issues).Code);
        var document = Assert.Single(preview.Documents);
        Assert.Equal("C-001", document.Reference);
        Assert.Equal("Costo registrado", document.TotalLabel);
        Assert.Null(document.Tax);
        Assert.Equal("01", document.CounterpartyAtsCode);
        Assert.Equal("ats_purchase_support_missing", Assert.Single(document.Issues).Code);

        vm.Period = vm.Period!.Value.AddMonths(1);
        Assert.Null(vm.Preview);
        vm.Period = null;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Single(requests);
    }

    [Fact]
    public async Task Ats_descarga_xml_del_periodo_revisado_y_descarta_una_vista_previa_anterior()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request);
            return request.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<iva />", Encoding.UTF8, "application/xml") }
                : Json(HttpStatusCode.OK, """
                    {"from":"2026-09-01","through":"2026-09-30","canExport":true,"issues":[],"documents":[]}
                    """);
        });
        var client = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new AtsPreviewViewModel(new AtsApi(client))
        {
            Period = new DateTimeOffset(2026, 9, 20, 0, 0, 0, TimeSpan.Zero),
            PeriodReviewed = true,
        };
        await vm.LoadCommand.ExecuteAsync(null);
        var preview = Assert.IsType<AtsPreview>(vm.Preview);
        Assert.Equal("/api/v1/reporting/ats/preview?year=2026&month=9&periodReviewed=true", requests[0].RequestUri!.PathAndQuery);
        var content = await vm.ExportAsync(preview);
        Assert.Equal("<iva />", Encoding.UTF8.GetString(Assert.IsType<byte[]>(content)));
        Assert.Equal("/api/v1/reporting/ats/export", requests[1].RequestUri!.AbsolutePath);
        vm.Period = vm.Period!.Value.AddMonths(1);
        Assert.False(vm.PeriodReviewed);
        Assert.Null(await vm.ExportAsync(preview));
        Assert.Equal(2, requests.Count);
    }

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
    public async Task JournalReportApi_serializa_el_periodo_y_recoge_todas_las_paginas()
    {
        var requests = new List<string>();
        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.PathAndQuery;
            requests.Add(path);
            var page = path.Contains("page=2", StringComparison.Ordinal) ? 2 : 1;
            return Json(HttpStatusCode.OK, JournalPageJson(page));
        });
        var api = new JournalReportApi(new ErpApiClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") }));

        var entries = await api.ListAllAsync(new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, entries.Count);
        Assert.Equal(
            "/api/v1/journal-entries?page=1&pageSize=100&from=2026-01-02&to=2026-01-31",
            requests[0]);
        Assert.Contains(requests, request => request.Contains("page=2&pageSize=100", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dashboard_carga_diario_mayor_y_pagina_diario_desde_el_servidor()
    {
        var handler = new StubHandler(ReportingResponse);
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api), new JournalReportApi(api));

        await WaitForIdleAsync(vm);

        Assert.True(vm.JournalEndpointAvailable);
        Assert.Single(vm.JournalRows);
        Assert.Single(vm.LedgerRows);
        Assert.Equal(2, vm.JournalTotalPages);

        await vm.NextJournalPageCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.JournalPage);
        Assert.Single(vm.JournalRows);
    }

    [Fact]
    public async Task Dashboard_conserva_ventas_y_stock_si_diario_aun_no_esta_disponible()
    {
        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/api/v1/journal-entries", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.NotFound, "{\"detail\":\"Endpoint pendiente.\"}");
            }

            return ReportingResponse(request);
        });
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api), new JournalReportApi(api));

        await WaitForIdleAsync(vm);

        Assert.False(vm.JournalEndpointAvailable);
        Assert.Equal("El libro diario no está disponible para su usuario en esta empresa.", vm.JournalMessage);
        Assert.DoesNotContain("ACC-03", vm.JournalMessage, StringComparison.Ordinal);
        Assert.Single(vm.SalesRows);
        Assert.Single(vm.LowStockItems);

        var file = await vm.CreateExcelExportAsync();

        Assert.NotNull(file);
    }

    [Fact]
    public async Task Dashboard_exporta_todas_las_paginas_en_un_libro_excel()
    {
        var handler = new StubHandler(ReportingResponse);
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api), new JournalReportApi(api));

        await WaitForIdleAsync(vm);
        var file = await vm.CreateExcelExportAsync();

        Assert.NotNull(file);
        Assert.EndsWith(".xlsx", file!.FileName, StringComparison.Ordinal);
        Assert.NotEmpty(file.Content);
        Assert.Equal("Reporte Excel preparado para guardar.", vm.SuccessMessage);
    }

    [Fact]
    public async Task Dashboard_exporta_rechaza_un_periodo_invertido()
    {
        var handler = new StubHandler(ReportingResponse);
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api));

        await WaitForIdleAsync(vm);
        vm.FromDate = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);
        vm.ToDate = new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);

        var file = await vm.CreateExcelExportAsync();

        Assert.Null(file);
        Assert.Equal("La fecha inicial no puede ser posterior a la fecha final.", vm.ErrorMessage);
    }

    [Fact]
    public void LedgerReportCalculator_agrupa_lineas_por_cuenta()
    {
        var entries = new[]
        {
            JournalEntry("2026-01-01", [JournalLine("101", "Caja", 10m, 0m)]),
            JournalEntry("2026-01-02", [
                JournalLine("101", "Caja", 5m, 0m),
                JournalLine("401", "Ventas", 0m, 15m),
            ]),
        };

        var ledger = LedgerReportCalculator.FromEntries(entries);

        Assert.Equal(2, ledger.Count);
        Assert.Equal(("101", 15m, 0m), (ledger[0].AccountCode, ledger[0].Debit, ledger[0].Credit));
        Assert.Equal(("401", 0m, 15m), (ledger[1].AccountCode, ledger[1].Debit, ledger[1].Credit));
    }

    [Fact]
    public void ExcelReportWriter_crea_un_libro_con_las_secciones_de_reportes()
    {
        var data = new ReportingExportData(
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31),
            [new SalesReportItem(SaleId, "V-001", "Cliente", new DateOnly(2026, 1, 2), "Confirmed", 10m, 1.2m, 11.2m)],
            [new StockItem(ProductId, "SKU-001", "Producto", "UND", true, 2m, 0m, 2m, 3m, 6m, 5m, true)],
            [JournalEntry("2026-01-02", [JournalLine("101", "Caja", 11.2m, 0m)])],
            [new LedgerReportItem("101", "Caja", 11.2m, 0m)]);

        var file = ExcelReportWriter.Create(data);

        using var archive = new ZipArchive(new MemoryStream(file.Content), ZipArchiveMode.Read);
        Assert.Equal("orvix-reportes-20260101-20260131.xlsx", file.FileName);
        Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
        Assert.NotNull(archive.GetEntry("xl/workbook.xml"));
        using var reader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var sheet = reader.ReadToEnd();
        Assert.Contains("Libro mayor", sheet, StringComparison.Ordinal);
        Assert.Contains("V-001", sheet, StringComparison.Ordinal);
    }

    [Fact]
    public void ExcelReportWriter_alinea_los_encabezados_con_los_datos_de_cada_seccion()
    {
        var data = new ReportingExportData(
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31),
            [new SalesReportItem(SaleId, "V-001", "Cliente", new DateOnly(2026, 1, 2), "Confirmed", 10m, 1.2m, 11.2m)],
            [new StockItem(ProductId, "SKU-001", "Producto", "UND", true, 2m, 0m, 2m, 3m, 6m, 5m, true)],
            [JournalEntry("2026-01-02", [JournalLine("101", "Caja", 11.2m, 0m)])],
            [new LedgerReportItem("101", "Caja", 11.2m, 0m)],
            CompanyName: "Comercial Andina Demo S.A.");

        var cells = ReadCells(ExcelReportWriter.Create(data));

        // El archivo identifica la empresa activa para comprobar que no mezcla datos de otra empresa.
        Assert.Equal("Empresa", cells[("A", 2)]);
        Assert.Equal("Comercial Andina Demo S.A.", cells[("B", 2)]);

        // Cada encabezado debe quedar en la misma columna que su valor en la fila siguiente.
        AssertHeaderAbove(cells, "Numero", "V-001");
        AssertHeaderAbove(cells, "SKU", "SKU-001");
        AssertHeaderAbove(cells, "Debe USD", "11.20", afterHeader: "Descripcion");
        AssertHeaderAbove(cells, "Codigo", "101");
        Assert.Contains(cells, c => c.Value == "Libro diario" && c.Key.Column == "A");
    }

    private static Dictionary<(string Column, int Row), string> ReadCells(ReportingExportFile file)
    {
        using var archive = new ZipArchive(new MemoryStream(file.Content), ZipArchiveMode.Read);
        using var stream = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var ns = System.Xml.Linq.XNamespace.Get("http://schemas.openxmlformats.org/spreadsheetml/2006/main");
        return System.Xml.Linq.XDocument.Load(stream).Descendants(ns + "c").ToDictionary(
            c =>
            {
                var reference = (string)c.Attribute("r")!;
                var split = reference.AsSpan().IndexOfAnyInRange('0', '9');
                return (reference[..split], int.Parse(reference[split..], System.Globalization.CultureInfo.InvariantCulture));
            },
            c => c.Value);
    }

    private static int RowOf(Dictionary<(string Column, int Row), string> cells, string value) =>
        cells.First(c => c.Value == value).Key.Row;

    private static void AssertHeaderAbove(
        Dictionary<(string Column, int Row), string> cells, string header, string value, string? afterHeader = null)
    {
        var headerCell = cells
            .Where(c => c.Value == header && (afterHeader is null || c.Key.Row == RowOf(cells, afterHeader)))
            .Select(c => c.Key)
            .First();
        Assert.True(cells.TryGetValue((headerCell.Column, headerCell.Row + 1), out var below),
            $"No hay dato debajo de «{header}».");
        Assert.Equal(value, below);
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
        Assert.Equal("Sin datos", vm.SalesTodayLabel);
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

    [Fact]
    public async Task Dashboard_muestra_el_periodo_y_la_paginacion_sin_guiones_ni_puntos_medios()
    {
        var handler = new StubHandler(ReportingResponse);
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var vm = new ReportingDashboardViewModel(new SalesApi(api), new InventoryApi(api), new JournalReportApi(api));
        await WaitForIdleAsync(vm);

        vm.FromDate = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        vm.ToDate = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
        await vm.ApplyFiltersCommand.ExecuteAsync(null);

        Assert.Equal("del 01/12/2026 al 31/12/2026", vm.SelectedRangeLabel);
        Assert.Equal("Datos actualizados del 01/12/2026 al 31/12/2026.", vm.SuccessMessage);
        Assert.Equal("Página 1 de 2, 21 asientos", vm.JournalPageLabel);
        foreach (var text in new[] { vm.SelectedRangeLabel, vm.SuccessMessage!, vm.JournalPageLabel, vm.SalesTodayLabel, vm.LowStockLabel })
        {
            Assert.DoesNotContain('—', text);
            Assert.DoesNotContain('–', text);
            Assert.DoesNotContain('·', text);
        }
    }

    [Theory]
    [InlineData("sales", "collection", "Cobro a cliente de Ventas")]
    [InlineData("purchases", "payment", "Pago a proveedor de Compras")]
    [InlineData("accounting", "manual", "Asiento manual de Contabilidad")]
    [InlineData("payroll", "payroll-run", "Rol de pagos de Nómina")]
    [InlineData("sales", "otro-tipo", "Documento de Ventas")]
    [InlineData("modulo-nuevo", "codigo-raro", "Documento de otro módulo")]
    public void Diario_describe_el_origen_del_asiento_sin_codigos_internos(string module, string type, string expected)
    {
        var entry = new JournalEntryReportItem(Guid.NewGuid(), new DateOnly(2026, 12, 21), "Cobro", "Posted",
            module, type, Guid.NewGuid(), DateTimeOffset.UnixEpoch, 10m, 10m, []);

        Assert.Equal(expected, entry.SourceLabel);
        Assert.DoesNotContain('·', entry.SourceLabel);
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

    private static HttpResponseMessage ReportingResponse(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/api/v1/sales/report", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, SalesReportJson);
        }

        if (path.StartsWith("/api/v1/stock", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, StockReportJson);
        }

        if (path.StartsWith("/api/v1/journal-entries", StringComparison.Ordinal))
        {
            var page = request.RequestUri.Query.Contains("page=2", StringComparison.Ordinal) ? 2 : 1;
            var pageSize = request.RequestUri.Query.Contains("pageSize=20", StringComparison.Ordinal) ? 20 : 100;
            var totalCount = pageSize == 20 ? 21 : 101;
            return Json(HttpStatusCode.OK, JournalPageJson(page, pageSize, totalCount));
        }

        return Json(HttpStatusCode.NotFound, "{\"detail\":\"Ruta no esperada.\"}");
    }

    private static string JournalPageJson(int page, int pageSize = 100, int totalCount = 101)
    {
        var id = page == 1 ? "0195a000-0000-7000-8000-00000000c111" : "0195a000-0000-7000-8000-00000000c112";
        var date = page == 1 ? "2026-01-02" : "2026-01-03";
        return $$"""
            {"items":[{"id":"{{id}}","accountingDate":"{{date}}","description":"Asiento {{page}}","status":"Posted","sourceModule":"sales","sourceDocumentType":"sale","sourceDocumentId":"0195a000-0000-7000-8000-00000000c113","postedAtUtc":"2026-01-03T00:00:00Z","totalDebit":10,"totalCredit":10,"lines":[{"lineNumber":1,"accountId":"0195a000-0000-7000-8000-00000000c114","accountCode":"101","accountName":"Caja","debit":10,"credit":0,"memo":null}]}],"totalCount":{{totalCount}},"page":{{page}},"pageSize":{{pageSize}}}
            """;
    }

    private static JournalEntryReportItem JournalEntry(string date, IReadOnlyList<JournalLineReportItem> lines) =>
        new(Guid.NewGuid(), DateOnly.Parse(date), "Asiento de prueba", "Posted", "sales", "sale",
            Guid.NewGuid(), DateTimeOffset.UtcNow, lines.Sum(line => line.Debit), lines.Sum(line => line.Credit), lines);

    private static JournalLineReportItem JournalLine(string code, string name, decimal debit, decimal credit) =>
        new(1, Guid.NewGuid(), code, name, debit, credit, null);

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
