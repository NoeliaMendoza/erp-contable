using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Modules.Payroll;
using ERP.Frontend.Modules.Payroll.ViewModels;
using ERP.Frontend.Modules.Payroll.Views;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;
using static ERP.UnitTests.Frontend.OperationsDashboardFrontendTests;

namespace ERP.UnitTests.Frontend;

public sealed class PayrollProductionFrontendTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Nomina_consulta_datos_de_empresa_activa_y_restringe_acciones_por_permiso()
    {
        var tenantId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var calls = new List<string>();
        var employee = new PayrollEmployee(employeeId, "0990000000001", "Ana Prueba", "Analista",
            new DateOnly(2026, 1, 1), null, 900m, "Active");
        var session = CreateSession(tenantId, "payroll.employees.read", "payroll.runs.read");
        HttpResponseMessage Respond(HttpRequestMessage request)
        {
            Assert.True(request.Headers.Contains("X-Tenant-Id"));
            calls.Add(request.RequestUri!.PathAndQuery);
            object payload = request.RequestUri.AbsolutePath.EndsWith("employees", StringComparison.Ordinal)
                ? new[] { employee }
                : Array.Empty<PayrollRun>();
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(payload, Web));
        }
        using var client = new HttpClient(new SessionHeadersHandler(session) { InnerHandler = new StubHandler(Respond) })
        { BaseAddress = new Uri("https://api.test/") };
        var api = new ErpApiClient(client).ForTenant(tenantId);
        var model = new PayrollViewModel(new PayrollApi(api), session);
        await WaitForLoadAsync(model);

        var loadedEmployee = Assert.Single(model.Employees);
        Assert.Equal("Ana Prueba", loadedEmployee.FullName);
        Assert.False(model.IsEmpty);
        Assert.False(model.CanRegisterNovelty);
        Assert.False(model.CanPost);
        model.SelectRunCommand.Execute(new PayrollRun(Guid.NewGuid(), DateTime.Today.Year, DateTime.Today.Month, 1,
            "Draft", DateOnly.FromDateTime(DateTime.Today), null, null, null, DateTimeOffset.UtcNow, null, null,
            0m, 0m, 0m, 0m, []));
        Assert.False(model.CanPostSelected);
        Assert.Contains(calls, path => path.StartsWith("/api/v1/payroll/runs?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Produccion_carga_ordenes_recetas_y_opciones_de_la_empresa_activa()
    {
        var tenantId = Guid.NewGuid();
        var recipeId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var calls = new List<string>();
        var session = CreateSession(tenantId, "inventory.production.read");
        HttpResponseMessage Respond(HttpRequestMessage request)
        {
            Assert.True(request.Headers.Contains("X-Tenant-Id"));
            var path = request.RequestUri!.AbsolutePath;
            calls.Add(path);
            object payload = path.EndsWith("options", StringComparison.Ordinal)
                ? new ProductionOptions([], [new(warehouseId, "BOD-01", "Bodega", true)], [])
                : path.EndsWith("recipes", StringComparison.Ordinal)
                    ? new PagedResult<ProductionRecipeOption>([new(recipeId, "REC-01", "Producto terminado", 1, true, productId, "Producto terminado", 1m)], 1, 1, 100)
                    : new PagedResult<ProductionOrderSummary>([], 0, 1, 50);
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(payload, Web));
        }
        using var client = new HttpClient(new SessionHeadersHandler(session) { InnerHandler = new StubHandler(Respond) })
        { BaseAddress = new Uri("https://api.test/") };
        var model = new ProductionViewModel(new ProductionApi(new ErpApiClient(client).ForTenant(tenantId)), session);
        await WaitForLoadAsync(model);

        Assert.Single(model.Recipes);
        Assert.Single(model.Warehouses);
        Assert.True(model.IsEmpty);
        Assert.False(model.CanWrite);
        Assert.False(model.CanComplete);
        Assert.False(model.CanCompleteSelected);
        Assert.False(model.CanCancelSelected);
        Assert.Contains("/api/v1/production/orders", calls);
    }

    [Fact]
    public async Task Nomina_registra_novedad_calcula_y_contabiliza_con_confirmacion()
    {
        var tenantId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var conceptId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var session = CreateSession(tenantId, "payroll.employees.read", "payroll.concepts.read",
            "payroll.novelties.read", "payroll.novelties.write", "payroll.runs.read",
            "payroll.runs.generate", "payroll.runs.post", "payroll.obligations.read");
        var employee = new PayrollEmployee(employeeId, "0990000000001", "Ana Prueba", "Analista",
            new DateOnly(2026, 1, 1), null, 900m, "Active");
        var concept = new PayrollConcept(conceptId, "HED", "Horas extra", "Income", "5101", "2101", true);
        PayrollNovelty Novelty() => new(Guid.NewGuid(), employeeId, employee.FullName, conceptId,
            concept.Code, concept.Name, DateTime.Today.Year, DateTime.Today.Month, 2m, null, "Parte 14", null,
            DateTimeOffset.UtcNow, false);
        PayrollRun Run(string status) => new(runId, DateTime.Today.Year, DateTime.Today.Month, 1, status,
            DateOnly.FromDateTime(DateTime.Today), null, status == "Posted" ? Guid.NewGuid() : null, null,
            DateTimeOffset.UtcNow, null, status == "Posted" ? DateTimeOffset.UtcNow : null,
            100m, 0m, 0m, 100m, []);
        // Como el servidor real: después de contabilizar, la consulta devuelve el rol contabilizado.
        var posted = false;
        PayrollRun PostRun()
        {
            posted = true;
            return Run("Posted");
        }
        HttpResponseMessage Respond(HttpRequestMessage request)
        {
            Assert.True(request.Headers.Contains("X-Tenant-Id"));
            var path = request.RequestUri!.AbsolutePath;
            object body = (request.Method, path) switch
            {
                (var method, _) when method == HttpMethod.Post && path == "/api/v1/payroll/novelties" => Novelty(),
                (var method, _) when method == HttpMethod.Post && path == "/api/v1/payroll/runs/generate" => Run("Draft"),
                (var method, _) when method == HttpMethod.Post && path.EndsWith("/post", StringComparison.Ordinal) => PostRun(),
                (_, "/api/v1/payroll/employees") => new[] { employee },
                (_, "/api/v1/payroll/concepts") => new[] { concept },
                (_, "/api/v1/payroll/novelties") => new[] { Novelty() },
                (_, "/api/v1/payroll/runs") => new[] { Run(posted ? "Posted" : "Draft") },
                _ => Array.Empty<PayrollObligation>(),
            };
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(body, Web));
        }

        using var client = new HttpClient(new SessionHeadersHandler(session) { InnerHandler = new StubHandler(Respond) })
        { BaseAddress = new Uri("https://api.test/") };
        var model = new PayrollViewModel(new PayrollApi(new ErpApiClient(client)), session);
        await WaitForLoadAsync(model);
        model.SelectedEmployee = employee;
        model.SelectedConcept = concept;
        model.SupportReference = "Parte 14";
        model.PrepareNoveltyCommand.Execute(null);
        Assert.True(model.ConfirmNovelty);
        await model.CreateNoveltyCommand.ExecuteAsync(null);
        Assert.Equal("Novedad registrada en el período.", model.SuccessMessage);
        Assert.True(model.CanRegisterNovelty);
        Assert.False(model.IsEmpty);

        model.ConfirmGenerate = true;
        await model.GenerateCommand.ExecuteAsync(null);
        Assert.NotNull(model.SelectedRun);
        Assert.Equal("Draft", model.SelectedRun.Status);
        Assert.True(model.CanPostSelected);
        model.ConfirmPost = true;
        await model.PostCommand.ExecuteAsync(null);
        Assert.Equal("Posted", model.SelectedRun!.Status);
        Assert.False(model.CanPostSelected);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task Nomina_bloquea_comandos_sin_confirmacion_con_datos_invalidos_o_durante_carga()
    {
        var tenantId = Guid.NewGuid();
        var session = CreateSession(tenantId, "payroll.employees.read", "payroll.concepts.read",
            "payroll.novelties.read", "payroll.novelties.write", "payroll.runs.read",
            "payroll.runs.generate", "payroll.runs.post", "payroll.obligations.read");
        var posts = 0;
        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(request =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    posts++;
                }
                return Json(HttpStatusCode.OK, "[]");
            }),
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") };
        var model = new PayrollViewModel(new PayrollApi(new ErpApiClient(client)), session);
        await WaitForLoadAsync(model);
        Assert.True(model.IsEmpty);

        await model.GenerateCommand.ExecuteAsync(null);
        model.ConfirmGenerate = true;
        model.IsBusy = true;
        await model.GenerateCommand.ExecuteAsync(null);
        model.IsBusy = false;
        model.IsBusy = true;
        await model.LoadCommand.ExecuteAsync(null);
        model.IsBusy = false;
        model.ConfirmGenerate = false;
        await model.GenerateCommand.ExecuteAsync(null);
        model.ConfirmPost = true;
        await model.PostCommand.ExecuteAsync(null);
        model.ConfirmNovelty = true;
        await model.CreateNoveltyCommand.ExecuteAsync(null);

        model.SelectedEmployee = new(Guid.NewGuid(), "0990000000001", "Ana", "Analista",
            new DateOnly(2025, 1, 1), null, 900m, "Active");
        model.SelectedConcept = new(Guid.NewGuid(), "HED", "Horas extra", "Income", "5101", "2101", true);
        model.NoveltyQuantity = 0m;
        await model.CreateNoveltyCommand.ExecuteAsync(null);
        model.NoveltyQuantity = 1m;
        model.NoveltyAmount = -1m;
        await model.CreateNoveltyCommand.ExecuteAsync(null);
        model.NoveltyAmount = null;
        model.ConfirmNovelty = false;
        await model.CreateNoveltyCommand.ExecuteAsync(null);

        Assert.Equal(0, posts);
        Assert.Null(model.ErrorMessage);
    }

    [Fact]
    public async Task Nomina_muestra_el_error_junto_a_cada_campo_y_no_pide_confirmacion_si_falta_un_dato()
    {
        var session = CreateSession(Guid.NewGuid(), "payroll.employees.read", "payroll.concepts.read",
            "payroll.novelties.read", "payroll.novelties.write");
        var posts = 0;
        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(request =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    posts++;
                }
                return Json(HttpStatusCode.OK, "[]");
            }),
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") };
        var model = new PayrollViewModel(new PayrollApi(new ErpApiClient(client)), session);
        await WaitForLoadAsync(model);

        model.NoveltyQuantity = 0m;
        model.NoveltyAmount = -5m;
        model.PrepareNoveltyCommand.Execute(null);

        Assert.False(model.ConfirmNovelty);
        Assert.Equal("Seleccione el empleado.", model.EmployeeError);
        Assert.StartsWith("Seleccione el concepto", model.ConceptError, StringComparison.Ordinal);
        Assert.StartsWith("La cantidad debe ser mayor que 0", model.QuantityError, StringComparison.Ordinal);
        Assert.StartsWith("El importe debe ser mayor que 0", model.AmountError, StringComparison.Ordinal);
        Assert.StartsWith("Indique el documento de respaldo", model.SupportError, StringComparison.Ordinal);

        // Al corregir un campo, su mensaje desaparece sin esperar a guardar.
        model.SelectedEmployee = new(Guid.NewGuid(), "0990000000001", "Ana", "Analista",
            new DateOnly(2025, 1, 1), null, 900m, "Active");
        model.NoveltyQuantity = 6m;
        model.SupportReference = "Hoja de horas";
        Assert.Null(model.EmployeeError);
        Assert.Null(model.QuantityError);
        Assert.Null(model.SupportError);
        Assert.NotNull(model.ConceptError);
        Assert.Equal(0, posts);
    }

    [Fact]
    public void Nomina_muestra_textos_en_espanol_sin_separadores()
    {
        var run = new PayrollRun(Guid.NewGuid(), 2026, 12, 2, "Posted", new DateOnly(2026, 12, 31), null, Guid.NewGuid(),
            null, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, 100m, 9.45m, 20m, 90.55m, []);
        var novelty = new PayrollNovelty(Guid.NewGuid(), Guid.NewGuid(), "Ana", Guid.NewGuid(), "HED", "Horas extra",
            2026, 12, 6m, 1234.5m, "Hoja de horas", null, DateTimeOffset.UtcNow, true);
        var employee = new PayrollEmployee(Guid.NewGuid(), "0990000000001", "Ana", "Analista",
            new DateOnly(2025, 1, 1), null, 900m, "Inactive");

        Assert.Equal("12/2026", run.PeriodText);
        Assert.Equal("Revisión 2", run.RevisionText);
        Assert.Equal("0 empleados", run.EmployeesText);
        Assert.True(run.IsPosted);
        Assert.Equal("Aplicada en el rol", novelty.StatusText);
        Assert.Equal("USD 1.234,50", novelty.AmountText);
        Assert.Equal("Se calcula", (novelty with { Amount = null }).AmountText);
        Assert.Equal("Pendiente", (novelty with { IsConsumed = false }).StatusText);
        Assert.Equal("Inactivo", employee.StatusText);
        Assert.DoesNotContain("·", run.PeriodText + run.RevisionText + novelty.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Produccion_crea_completa_y_cancela_orden_con_reintento_idempotente()
    {
        var tenantId = Guid.NewGuid();
        var recipeId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var session = CreateSession(tenantId, "inventory.production.read", "inventory.production.write",
            "inventory.production.complete", "inventory.production.cancel");
        var requests = new List<(string Method, string Path, string? Body)>();
        var status = "Draft";
        string? cancellationReason = null;
        var completeFailures = 1;
        var summary = new ProductionOrderSummary(orderId, recipeId, "REC-01", 1, productId,
            "PT-01", "Producto terminado", warehouseId, "Bodega", DateOnly.FromDateTime(DateTime.Today),
            status, 2m, 6m, null, null, DateTimeOffset.UtcNow);
        ProductionOrder Detail() => new(summary with { Status = status },
            [new(materialId, "MP-01", "Materia prima", "u", 2m, 3m, 6m, 10m, 0m,
                status == "Completed" ? 2m : null, null, null, null, null)],
            0m, status == "Completed" ? 0m : null, status == "Completed" ? 6m : null,
            status == "Completed" ? 3m : null, null, null,
            status == "Completed" ? DateOnly.FromDateTime(DateTime.Today) : null,
            status == "Completed" ? Guid.NewGuid() : null, status == "Completed" ? Guid.NewGuid() : null,
            status == "Completed" ? Guid.NewGuid() : null, null, null,
            status == "Cancelled" ? DateOnly.FromDateTime(DateTime.Today) : null,
            cancellationReason,
            status == "Cancelled" ? Guid.NewGuid() : null, status == "Cancelled" ? Guid.NewGuid() : null,
            status == "Cancelled" ? Guid.NewGuid() : null, null, null, null);
        HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            requests.Add((request.Method.Method, path, body));
            if (path.EndsWith("/complete", StringComparison.Ordinal) && completeFailures-- > 0)
            {
                return Json(HttpStatusCode.ServiceUnavailable, """{ "title": "Servicio no disponible", "status": 503 }""");
            }
            if (path.EndsWith("/complete", StringComparison.Ordinal))
            {
                status = "Completed";
            }
            if (path.EndsWith("/cancel", StringComparison.Ordinal))
            {
                status = "Cancelled";
                cancellationReason = JsonDocument.Parse(body!).RootElement.GetProperty("reason").GetString();
            }
            object payload = (request.Method, path) switch
            {
                (var method, "/api/v1/production/orders") when method == HttpMethod.Post => Detail(),
                (var method, var route) when method == HttpMethod.Post && route.EndsWith("/complete", StringComparison.Ordinal) => Detail(),
                (var method, var route) when method == HttpMethod.Post && route.EndsWith("/cancel", StringComparison.Ordinal) => Detail(),
                (_, "/api/v1/production/options") => new ProductionOptions(
                    [new(productId, "PT-01", "Producto terminado", "u")],
                    [new(warehouseId, "BOD-01", "Bodega", true)], []),
                (_, "/api/v1/production/recipes") => new PagedResult<ProductionRecipeOption>(
                    [new(recipeId, "REC-01", "Producto terminado", 1, true, productId, "Producto terminado", 1m)], 1, 1, 100),
                (_, "/api/v1/production/orders") => new PagedResult<ProductionOrderSummary>([summary with { Status = status }], 1, 1, 50),
                _ => Detail(),
            };
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(payload, Web));
        }
        using var client = new HttpClient(new SessionHeadersHandler(session) { InnerHandler = new StubHandler(Respond) })
        { BaseAddress = new Uri("https://api.test/") };
        var model = new ProductionViewModel(new ProductionApi(new ErpApiClient(client)), session);
        await WaitForLoadAsync(model);
        Assert.False(model.IsEmpty);
        model.IsBusy = true;
        await model.LoadCommand.ExecuteAsync(null);
        model.IsBusy = false;
        model.ConfirmCreate = false;
        await model.CreateCommand.ExecuteAsync(null);
        model.ConfirmCreate = true;
        model.IsBusy = true;
        await model.CreateCommand.ExecuteAsync(null);
        model.IsBusy = false;
        await model.CreateCommand.ExecuteAsync(null);
        Assert.DoesNotContain(requests, request => request.Method == "POST");
        model.SelectedRecipe = Assert.Single(model.Recipes);
        model.SelectedWarehouse = null;
        await model.CreateCommand.ExecuteAsync(null);
        model.SelectedWarehouse = Assert.Single(model.Warehouses);
        model.Quantity = 0m;
        await model.CreateCommand.ExecuteAsync(null);
        model.Quantity = 1m;
        model.ConfirmCreate = true;
        await model.CreateCommand.ExecuteAsync(null);
        Assert.Contains("borrador", model.SuccessMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(model.IsEmpty);
        await WaitForDetailAsync(model);
        Assert.True(model.CanCompleteSelected);
        Assert.True(model.CanCancelSelected);
        var material = Assert.Single(model.Materials);
        Assert.Equal(10m, material.Available);
        model.ActualQuantity = 0m;
        model.ConfirmComplete = true;
        await model.CompleteCommand.ExecuteAsync(null);
        model.ConfirmComplete = true;
        model.ActualQuantity = 2m;
        await model.CompleteCommand.ExecuteAsync(null);
        Assert.Equal("Registre al menos un consumo real positivo.", model.ErrorMessage);
        material.Quantity = 2m;
        model.ActualQuantity = 2m;
        model.ConfirmComplete = true;
        await model.CompleteCommand.ExecuteAsync(null);
        var firstOperation = JsonDocument.Parse(Assert.Single(requests.Where(r => r.Path.EndsWith("/complete", StringComparison.Ordinal)).Select(r => r.Body))!);
        Assert.Equal("Servicio no disponible", model.ErrorMessage);
        model.ConfirmComplete = true;
        await model.CompleteCommand.ExecuteAsync(null);
        var completionBodies = requests.Where(r => r.Path.EndsWith("/complete", StringComparison.Ordinal)).Select(r => r.Body!).ToArray();
        Assert.Equal(2, completionBodies.Length);
        Assert.Equal(firstOperation.RootElement.GetProperty("operationId").GetGuid(),
            JsonDocument.Parse(completionBodies[1]).RootElement.GetProperty("operationId").GetGuid());
        Assert.Equal("Completed", model.Detail!.Order.Status);
        Assert.False(model.CanCompleteSelected);
        Assert.True(model.CanCancelSelected);
        Assert.NotNull(model.Detail.JournalEntryId);
        Assert.NotNull(model.Detail.ConsumptionMovementId);

        model.ConfirmCancel = true;
        await model.CancelCommand.ExecuteAsync(null);
        Assert.DoesNotContain(requests, request => request.Path.EndsWith("/cancel", StringComparison.Ordinal));
        model.CancellationReason = "Corrección de lote";
        model.ConfirmCancel = true;
        await model.CancelCommand.ExecuteAsync(null);
        Assert.Equal("Cancelled", model.Detail!.Order.Status);
        Assert.False(model.CanCancelSelected);
        Assert.Equal("Corrección de lote", model.Detail.CancellationReason);
    }

    [Fact]
    public async Task Vistas_de_nomina_y_produccion_se_muestran_en_Avalonia_headless()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var session = CreateSession(Guid.NewGuid());
            using var client = new HttpClient(new StubHandler(_ => Json(HttpStatusCode.OK, "[]")))
            { BaseAddress = new Uri("https://api.test/") };
            var payroll = new PayrollView { DataContext = new PayrollViewModel(new PayrollApi(new ErpApiClient(client)), session) };
            var production = new ProductionView { DataContext = new ProductionViewModel(new ProductionApi(new ErpApiClient(client)), session) };
            var payrollWindow = HeadlessUi.Show(payroll);
            var productionWindow = HeadlessUi.Show(production);
            await HeadlessUi.SettleAsync();
            HeadlessUi.Render(payrollWindow);
            HeadlessUi.Render(productionWindow);
            Assert.IsType<PayrollViewModel>(payroll.DataContext);
            Assert.IsType<ProductionViewModel>(production.DataContext);
        });
    }

    [Fact]
    public async Task Emision_SRI_permite_revisar_xml_y_rotula_la_autorizacion_como_simulada()
    {
        var tenantId = Guid.NewGuid();
        var saleId = Guid.NewGuid();
        var summary = new SimulatedInvoiceSummary(saleId, "V-001", "Cliente Ficticio",
            new DateOnly(2026, 12, 21), 17.25m, "SimulatedAuthorized", 1,
            "1234567890123456789012345678901234567890123456789", "001", "001", "2.1.0");
        var detail = new SimulatedInvoiceDetail(saleId, "V-001", "Cliente Ficticio",
            new DateOnly(2026, 12, 21), 17.25m, "SimulatedAuthorized", 1,
            summary.AccessKey, "001", "001", "2.1.0", "<factura />");
        var handler = new StubHandler(request =>
        {
            var payload = request.RequestUri!.AbsolutePath.EndsWith("/simulated-invoices", StringComparison.Ordinal)
                ? JsonSerializer.Serialize(new PagedResult<SimulatedInvoiceSummary>([summary], 1, 1, 20), Web)
                : JsonSerializer.Serialize(detail, Web);
            return Json(HttpStatusCode.OK, payload);
        });
        using var client = new HttpClient(new SessionHeadersHandler(
            CreateSession(tenantId, "sales.invoices.read"))
        { InnerHandler = handler })
        { BaseAddress = new Uri("https://api.test/") };
        var model = new SriIssuanceViewModel(new SalesApi(new ErpApiClient(client)),
            CreateSession(tenantId, "sales.invoices.read"));
        await WaitForLoadAsync(model);

        var invoice = Assert.Single(model.Invoices);
        await model.SelectInvoiceCommand.ExecuteAsync(invoice);

        Assert.Equal("Autorización simulada; sin envío al SRI", invoice.ElectronicStatusLabel);
        Assert.Equal("<factura />", model.SelectedDetails!.Xml);
    }

    [Fact]
    public async Task Nomina_registra_empleado_valida_cedula_y_datos_y_recarga_la_lista()
    {
        var tenantId = Guid.NewGuid();
        var posts = new List<string>();
        var session = CreateSession(tenantId, "payroll.employees.read", "payroll.employees.write");
        HttpResponseMessage Respond(HttpRequestMessage request)
        {
            if (request.Method == HttpMethod.Post)
            {
                posts.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                return Json(HttpStatusCode.Created, JsonSerializer.Serialize(new PayrollEmployee(Guid.NewGuid(),
                    "1710034065", "Luis Prueba", "Bodeguero", new DateOnly(2026, 12, 1), null, 482m, "Active"), Web));
            }
            object payload = request.RequestUri!.AbsolutePath.EndsWith("employees", StringComparison.Ordinal)
                ? Array.Empty<PayrollEmployee>()
                : Array.Empty<PayrollRun>();
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(payload, Web));
        }
        using var client = new HttpClient(new SessionHeadersHandler(session) { InnerHandler = new StubHandler(Respond) })
        { BaseAddress = new Uri("https://api.test/") };
        var model = new PayrollViewModel(new PayrollApi(new ErpApiClient(client)), session);
        await WaitForLoadAsync(model);
        Assert.True(model.CanManageEmployees);

        model.EmployeeIdentification = "17100A";
        await model.CreateEmployeeCommand.ExecuteAsync(null);
        Assert.Equal("Ingrese una cédula ecuatoriana de 10 dígitos.", model.ErrorMessage);

        model.EmployeeIdentification = " 1710034065 ";
        model.EmployeeFullName = "Luis Prueba";
        model.EmployeePosition = "";
        await model.CreateEmployeeCommand.ExecuteAsync(null);
        Assert.Contains("Complete nombres, cargo", model.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(posts);

        model.ErrorMessage = null;
        model.EmployeePosition = "Bodeguero";
        model.EmployeeHireDate = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        model.EmployeeMonthlySalary = 482m;
        await model.CreateEmployeeCommand.ExecuteAsync(null);
        await WaitForLoadAsync(model);

        var body = Assert.Single(posts);
        Assert.Contains("\"identification\":\"1710034065\"", body, StringComparison.Ordinal);
        Assert.Contains("\"hireDate\":\"2026-12-01\"", body, StringComparison.Ordinal);
        Assert.Equal("Empleado Luis Prueba registrado.", model.SuccessMessage);
        Assert.Equal(string.Empty, model.EmployeeFullName);
        Assert.Equal(0m, model.EmployeeMonthlySalary);
    }

    [Fact]
    public async Task Nomina_sin_permiso_de_escritura_no_registra_empleados()
    {
        var tenantId = Guid.NewGuid();
        var posts = 0;
        var session = CreateSession(tenantId, "payroll.employees.read");
        using var client = new HttpClient(new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(request =>
            {
                if (request.Method == HttpMethod.Post) posts++;
                return Json(HttpStatusCode.OK, "[]");
            })
        })
        { BaseAddress = new Uri("https://api.test/") };
        var model = new PayrollViewModel(new PayrollApi(new ErpApiClient(client)), session);
        await WaitForLoadAsync(model);

        model.EmployeeIdentification = "1710034065";
        await model.CreateEmployeeCommand.ExecuteAsync(null);

        Assert.False(model.CanManageEmployees);
        Assert.Equal(0, posts);
        Assert.Null(model.ErrorMessage);
    }

    [Fact]
    public async Task Emision_SRI_pagina_facturas_y_rotula_cada_estado_simulado()
    {
        var tenantId = Guid.NewGuid();
        static SimulatedInvoiceSummary Invoice(int n, string status) => new(Guid.NewGuid(), $"V-{n:000}", "Cliente Ficticio",
            new DateOnly(2026, 12, 21), 10m + n, status, n, new string('1', 49), "001", "001", "2.1.0");
        var first = Enumerable.Range(1, 20).Select(n => Invoice(n, n % 2 == 0 ? "SimulatedSigned" : "SimulatedGenerated")).ToList();
        var second = new List<SimulatedInvoiceSummary> { Invoice(21, "Otro") };
        var requested = new List<string>();
        var session = CreateSession(tenantId, "sales.invoices.read");
        using var client = new HttpClient(new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(request =>
            {
                requested.Add(request.RequestUri!.PathAndQuery);
                var page = request.RequestUri.Query.Contains("page=2", StringComparison.Ordinal) ? 2 : 1;
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(
                    new PagedResult<SimulatedInvoiceSummary>(page == 1 ? first : second, 21, page, 20), Web));
            })
        })
        { BaseAddress = new Uri("https://api.test/") };
        var model = new SriIssuanceViewModel(new SalesApi(new ErpApiClient(client)), session);
        await WaitForLoadAsync(model);

        Assert.Equal(20, model.Invoices.Count);
        Assert.Equal(2, model.TotalPages);
        Assert.False(model.CanGoPrevious);
        Assert.True(model.CanGoNext);
        Assert.False(model.IsEmpty);
        Assert.False(model.HasSelectedInvoice);
        Assert.Equal("XML generado (simulación)", model.Invoices[0].ElectronicStatusLabel);
        Assert.Equal("Firma simulada", model.Invoices[1].ElectronicStatusLabel);
        model.SelectedInvoice = model.Invoices[0];

        await model.NextPageCommand.ExecuteAsync(null);
        await WaitForLoadAsync(model);
        Assert.Equal(2, model.Page);
        Assert.Equal("Estado simulado", Assert.Single(model.Invoices).ElectronicStatusLabel);
        Assert.Null(model.SelectedInvoice);
        Assert.False(model.CanGoNext);
        await model.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, model.Page);

        await model.PreviousPageCommand.ExecuteAsync(null);
        await WaitForLoadAsync(model);
        Assert.Equal(1, model.Page);
        await model.PreviousPageCommand.ExecuteAsync(null);
        await model.SelectInvoiceCommand.ExecuteAsync(null);
        Assert.Equal(1, model.Page);
        Assert.Contains(requested, path => path.Contains("page=2", StringComparison.Ordinal));
    }

    [Fact]
    public void Emision_SRI_sin_permiso_no_consulta_facturas()
    {
        var calls = 0;
        var session = CreateSession(Guid.NewGuid());
        using var client = new HttpClient(new StubHandler(_ =>
        {
            calls++;
            return Json(HttpStatusCode.OK, "{}");
        }))
        { BaseAddress = new Uri("https://api.test/") };
        var model = new SriIssuanceViewModel(new SalesApi(new ErpApiClient(client)), session);

        Assert.False(model.CanRead);
        Assert.False(model.IsEmpty);
        Assert.Equal(0, calls);
    }

    private static SessionState CreateSession(Guid tenantId, params string[] permissions)
    {
        var session = new SessionState();
        session.SignIn("test@example.local");
        session.SelectTenant(tenantId, "Empresa de prueba");
        session.SetTenantDetails(permissions, ["payroll", "inventory"]);
        return session;
    }

    private static async Task WaitForLoadAsync(ERP.Frontend.Shared.Mvvm.ViewModelBase model)
    {
        var timeout = Environment.TickCount64 + 5000;
        while (model.IsBusy && Environment.TickCount64 < timeout)
            await Task.Delay(20);
        Assert.False(model.IsBusy);
        Assert.Null(model.ErrorMessage);
    }

    private static async Task WaitForDetailAsync(ProductionViewModel model)
    {
        var timeout = Environment.TickCount64 + 5000;
        while ((model.Detail is null || model.IsBusy) && Environment.TickCount64 < timeout)
        {
            await Task.Delay(20);
        }
        Assert.NotNull(model.Detail);
        Assert.Null(model.ErrorMessage);
    }
}
