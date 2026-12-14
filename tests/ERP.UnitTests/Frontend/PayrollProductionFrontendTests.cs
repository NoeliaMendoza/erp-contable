using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Modules.Payroll;
using ERP.Frontend.Modules.Payroll.ViewModels;
using ERP.Frontend.Modules.Payroll.Views;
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

        Assert.Single(model.Employees);
        Assert.Equal("Ana Prueba", model.Employees[0].FullName);
        Assert.False(model.CanPost);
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
        HttpResponseMessage Respond(HttpRequestMessage request)
        {
            Assert.True(request.Headers.Contains("X-Tenant-Id"));
            var path = request.RequestUri!.AbsolutePath;
            object body = (request.Method, path) switch
            {
                (var method, _) when method == HttpMethod.Post && path == "/api/v1/payroll/novelties" => Novelty(),
                (var method, _) when method == HttpMethod.Post && path == "/api/v1/payroll/runs/generate" => Run("Draft"),
                (var method, _) when method == HttpMethod.Post && path.EndsWith("/post", StringComparison.Ordinal) => Run("Posted"),
                (_, "/api/v1/payroll/employees") => new[] { employee },
                (_, "/api/v1/payroll/concepts") => new[] { concept },
                (_, "/api/v1/payroll/novelties") => new[] { Novelty() },
                (_, "/api/v1/payroll/runs") => new[] { Run("Draft") },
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
        model.ConfirmNovelty = true;
        await model.CreateNoveltyCommand.ExecuteAsync(null);
        Assert.Equal("Novedad registrada en el período.", model.SuccessMessage);

        model.ConfirmGenerate = true;
        await model.GenerateCommand.ExecuteAsync(null);
        Assert.NotNull(model.SelectedRun);
        Assert.Equal("Draft", model.SelectedRun.Status);
        model.ConfirmPost = true;
        await model.PostCommand.ExecuteAsync(null);
        Assert.Equal("Posted", model.SelectedRun!.Status);
        Assert.False(model.IsBusy);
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
}
