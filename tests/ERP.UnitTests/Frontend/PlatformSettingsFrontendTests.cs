using System.Net;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class PlatformSettingsFrontendTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid TaxpayerId = Guid.Parse("0195a000-0000-7000-8000-000000000011");
    private static readonly Guid EstablishmentId = Guid.Parse("0195a000-0000-7000-8000-000000000012");
    private static readonly Guid PointId = Guid.Parse("0195a000-0000-7000-8000-000000000013");
    private static readonly Guid BranchId = Guid.Parse("0195a000-0000-7000-8000-000000000014");
    private static readonly Guid ActorId = Guid.Parse("0195a000-0000-7000-8000-000000000015");

    [Fact]
    public async Task Dashboard_carga_guarda_configuracion_crea_recursos_y_filtra_auditoria()
    {
        var requests = new List<(HttpMethod Method, string Path, string? Body)>();
        var handler = new StubHandler(async request =>
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync();
            var path = request.RequestUri!.PathAndQuery;
            requests.Add((request.Method, path, body));
            return Respond(request.Method, path, body);
        });
        var vm = CreateDashboard(handler, [
            "platform.tenant.manage", "platform.taxpayers.manage", "platform.audit.read",
        ]);
        await vm.LoadCommand.ExecutionTask!;

        Assert.True(vm.CanManageTenant);
        Assert.True(vm.CanManageTaxpayer);
        Assert.True(vm.CanReadAudit);
        Assert.Equal(2, vm.Taxpayers.Count);
        Assert.Equal(1, vm.BranchCount);
        Assert.Single(vm.Establishments);
        Assert.Single(vm.EmissionPoints);
        Assert.Single(vm.AuditEntries);
        Assert.Equal("Empresa Andina", vm.TenantName);
        Assert.Equal("1799999990001", vm.TaxpayerRuc);

        vm.TenantName = "Empresa actualizada";
        await vm.SaveTenantNameCommand.ExecuteAsync(null);
        Assert.Contains("guardados", vm.SuccessMessage, StringComparison.Ordinal);

        vm.TaxpayerLegalName = "Razón social actualizada";
        vm.TaxpayerTradeName = "Nombre comercial";
        vm.TaxpayerTaxRegimeCode = "GENERAL";
        vm.TaxpayerKeepsAccounting = true;
        vm.TaxpayerIsWithholdingAgent = true;
        await vm.SaveTaxpayerCommand.ExecuteAsync(null);
        Assert.Equal("Razón social", vm.TaxpayerLegalName);

        vm.NewEstablishmentCode = "002";
        vm.NewEstablishmentName = "Sucursal Norte";
        await vm.CreateEstablishmentCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.NewEstablishmentCode);

        vm.NewPointCode = "002";
        vm.NewPointDescription = "Caja norte";
        await vm.CreateEmissionPointCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.NewPointCode);

        var establishment = vm.Establishments.Single();
        vm.SelectedEstablishment = establishment;
        vm.EstablishmentName = "Establecimiento editado";
        vm.EstablishmentAddress = "Av. Central";
        await vm.SaveEstablishmentCommand.ExecuteAsync(null);
        await vm.ToggleEstablishmentCommand.ExecuteAsync(establishment);

        var point = vm.EmissionPoints.Single();
        vm.SelectedEmissionPoint = point;
        vm.EmissionPointDescription = "Caja actualizada";
        vm.EmissionPointIsActive = false;
        await vm.SaveEmissionPointCommand.ExecuteAsync(null);
        await vm.ToggleEmissionPointCommand.ExecuteAsync(point);

        vm.AuditFromUtc = "2026-12-04T00:00:00Z";
        vm.AuditToUtc = "2026-12-05T00:00:00Z";
        vm.AuditActorFilter = ActorId.ToString();
        vm.AuditActionFilter = "branch.suspended";
        await vm.LoadAuditCommand.ExecuteAsync(null);

        Assert.Contains(requests, request => request.Method == HttpMethod.Put && request.Path == "/api/v1/tenant/current");
        Assert.Contains(requests, request => request.Method == HttpMethod.Put && request.Path == $"/api/v1/tenant/taxpayers/{TaxpayerId}");
        Assert.Contains(requests, request => request.Method == HttpMethod.Post && request.Path == "/api/v1/tenant/taxpayers/establishments");
        Assert.Contains(requests, request => request.Method == HttpMethod.Put && request.Path == $"/api/v1/tenant/taxpayers/establishments/{EstablishmentId}");
        Assert.Contains(requests, request => request.Method == HttpMethod.Post && request.Path == "/api/v1/tenant/taxpayers/emission-points");
        Assert.Contains(requests, request => request.Method == HttpMethod.Put && request.Path == $"/api/v1/tenant/taxpayers/emission-points/{PointId}");
        Assert.Contains(requests, request => request.Path.Contains("fromUtc=", StringComparison.Ordinal)
            && request.Path.Contains($"actorUserId={ActorId:D}", StringComparison.Ordinal)
            && request.Path.Contains("action=branch.suspended", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Usuario_sin_permisos_de_edicion_no_ve_esa_configuracion_ni_carga_auditoria()
    {
        var requests = new List<string>();
        var vm = CreateDashboard(new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.AbsolutePath);
            return Respond(request.Method, request.RequestUri.PathAndQuery, null);
        }), ["platform.tenant.read", "platform.taxpayers.read"]);
        await vm.LoadCommand.ExecutionTask!;

        Assert.False(vm.CanManageTenant);
        Assert.False(vm.CanManageTaxpayer);
        Assert.False(vm.CanReadAudit);
        Assert.DoesNotContain(requests, path => path.EndsWith("/tenant/audit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dashboard_muestra_error_de_api_y_no_falla_si_las_selecciones_se_limpian()
    {
        var handler = new StubHandler(request =>
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/tenant/taxpayers", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.Forbidden, new { title = "Acceso denegado", detail = "Sin permiso", status = 403 });
            return Respond(request.Method, request.RequestUri!.PathAndQuery, null);
        });
        var vm = CreateDashboard(handler, []);
        await vm.LoadCommand.ExecutionTask!;

        Assert.Equal("Sin permiso", vm.ErrorMessage);
        vm.SelectedTaxpayer = null;
        vm.SelectedEstablishment = null;
        vm.SelectedEmissionPoint = null;
        Assert.Null(vm.SelectedTaxpayer);
        Assert.Null(vm.SelectedEstablishment);
        Assert.Null(vm.SelectedEmissionPoint);
    }

    [Fact]
    public async Task Sucursales_permite_cambiar_estado_y_muestra_el_error_de_api()
    {
        var status = HttpStatusCode.OK;
        var vm = CreateBranches(new StubHandler(request =>
        {
            if (request.Method == HttpMethod.Patch)
                return status == HttpStatusCode.OK
                    ? JsonResponse(status, Branch(false))
                    : JsonResponse(HttpStatusCode.Forbidden, new { title = "Acceso denegado", detail = "Sin permiso", status = 403 });
            return JsonResponse(HttpStatusCode.OK, new[] { Branch(true) });
        }), ["platform.branches.manage"]);
        await vm.LoadCommand.ExecutionTask!;

        var branch = vm.Branches.Single();
        await vm.ToggleStatusCommand.ExecuteAsync(branch);
        Assert.False(vm.Branches.Single().IsActive);
        Assert.Contains("suspendida", vm.SuccessMessage, StringComparison.Ordinal);

        status = HttpStatusCode.Forbidden;
        await vm.ToggleStatusCommand.ExecuteAsync(vm.Branches.Single());
        Assert.Equal("Sin permiso", vm.ErrorMessage);
    }

    [Theory]
    [InlineData("emission_point.created", "Punto de emisión creado")]
    [InlineData("branch.suspended", "Sucursal suspendida")]
    [InlineData("tenant_settings.updated", "Datos de la empresa actualizados")]
    [InlineData("taxpayer.updated", "Datos del contribuyente actualizados")]
    [InlineData("tenant.settings.updated", "Datos de la empresa actualizados")]
    [InlineData("payroll_run.posted", "Payroll run posted")]
    public void Auditoria_muestra_la_accion_en_texto_legible(string action, string expected)
    {
        var entry = new AuditEntry(Guid.NewGuid(), Guid.NewGuid(), null, null, DateTimeOffset.UtcNow, action, null);

        Assert.Equal(expected, entry.ActionText);
        Assert.DoesNotContain("_", entry.ActionText, StringComparison.Ordinal);
    }

    [Fact]
    public void Sucursal_muestra_estado_y_accion_en_espanol()
    {
        var active = new Branch(Guid.NewGuid(), "SUC-02", "Sucursal Avenida Quito", null, null, true);

        Assert.Equal("Activa", active.StatusText);
        Assert.Equal("Suspender", active.ActionText);
        Assert.Equal("Sin ciudad", active.CityText);
        Assert.Equal("Suspendida", (active with { IsActive = false }).StatusText);
        Assert.Equal("Reactivar", (active with { IsActive = false }).ActionText);
    }

    [Fact]
    public async Task Filtros_de_auditoria_aceptan_fechas_correo_y_accion_en_espanol()
    {
        var requests = new List<string>();
        var vm = CreateDashboard(new StubHandler(request =>
        {
            var path = request.RequestUri!.PathAndQuery;
            requests.Add(path);
            if (path.StartsWith("/api/v1/tenant/audit", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, new[]
                {
                    new AuditEntry(Guid.NewGuid(), Guid.NewGuid(), ActorId, "ana@example.test", DateTimeOffset.UtcNow, "branch.created", null),
                    new AuditEntry(Guid.NewGuid(), Guid.NewGuid(), ActorId, "ana@example.test", DateTimeOffset.UtcNow, "taxpayer.updated", null),
                    new AuditEntry(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "luis@example.test", DateTimeOffset.UtcNow, "branch.created", null),
                });
            return Respond(request.Method, request.RequestUri.AbsolutePath, null);
        }), ["platform.tenant.read", "platform.audit.read"]);
        await vm.LoadCommand.ExecutionTask!;

        vm.AuditFromUtc = "31/13/2026";
        await vm.LoadAuditCommand.ExecuteAsync(null);
        Assert.StartsWith("Escriba las fechas como día/mes/año", vm.AuditFilterError, StringComparison.Ordinal);

        vm.AuditFromUtc = "05/12/2026";
        vm.AuditToUtc = "01/12/2026";
        await vm.LoadAuditCommand.ExecuteAsync(null);
        Assert.Equal("La fecha «Desde» no puede ser posterior a «Hasta».", vm.AuditFilterError);

        vm.AuditToUtc = "21/12/2026";
        vm.AuditActorFilter = "ANA@example.test";
        vm.AuditActionFilter = "sucursal";
        await vm.LoadAuditCommand.ExecuteAsync(null);

        Assert.Null(vm.AuditFilterError);
        var entry = Assert.Single(vm.AuditEntries);
        Assert.Equal("Sucursal creada", entry.ActionText);
        var query = requests.Last(path => path.StartsWith("/api/v1/tenant/audit", StringComparison.Ordinal));
        Assert.Contains("fromUtc=", query, StringComparison.Ordinal);
        Assert.Contains("toUtc=", query, StringComparison.Ordinal);
        Assert.DoesNotContain("action=", query, StringComparison.Ordinal);
    }

    private static DashboardViewModel CreateDashboard(HttpMessageHandler handler, IReadOnlyList<string> permissions)
    {
        var session = CreateSession(permissions);
        var api = new ErpApiClient(new HttpClient(new SessionHeadersHandler(session) { InnerHandler = handler })
        {
            BaseAddress = new Uri("https://api.test/"),
        });
        return new DashboardViewModel(api, session, null!);
    }

    private static BranchesViewModel CreateBranches(HttpMessageHandler handler, IReadOnlyList<string> permissions)
    {
        var session = CreateSession(permissions);
        var api = new ErpApiClient(new HttpClient(new SessionHeadersHandler(session) { InnerHandler = handler })
        {
            BaseAddress = new Uri("https://api.test/"),
        });
        return new BranchesViewModel(api, session);
    }

    private static SessionState CreateSession(IReadOnlyList<string> permissions)
    {
        var session = new SessionState();
        session.SignIn("ana@example.test");
        session.SelectTenant(Guid.NewGuid(), "Empresa Andina");
        session.SetTenantDetails(permissions, ["platform"]);
        return session;
    }

    private static HttpResponseMessage Respond(HttpMethod method, string path, string? body)
    {
        if (method == HttpMethod.Get && path.StartsWith("/api/v1/tenant/taxpayers", StringComparison.Ordinal))
            return JsonResponse(HttpStatusCode.OK, Taxpayers());
        if (method == HttpMethod.Get && path == "/api/v1/tenant/branches")
            return JsonResponse(HttpStatusCode.OK, new[] { Branch(true) });
        if (method == HttpMethod.Get && path.StartsWith("/api/v1/tenant/audit", StringComparison.Ordinal))
            return JsonResponse(HttpStatusCode.OK, new[] { new AuditEntry(Guid.NewGuid(), Guid.NewGuid(), ActorId,
                "ana@example.test", DateTimeOffset.UtcNow, "tenant.settings.updated", "tenant") });
        if (method == HttpMethod.Put && path == "/api/v1/tenant/current")
            return JsonResponse(HttpStatusCode.OK, new CurrentTenant(Guid.NewGuid(), "Empresa actualizada", "Active", [], []));
        if (path.StartsWith("/api/v1/tenant/taxpayers/", StringComparison.Ordinal) && method == HttpMethod.Put)
            return JsonResponse(HttpStatusCode.OK, Taxpayers()[0]);
        if (path == "/api/v1/tenant/taxpayers/establishments" && method == HttpMethod.Post)
            return JsonResponse(HttpStatusCode.Created, NewEstablishment());
        if (path == $"/api/v1/tenant/taxpayers/establishments/{EstablishmentId}" && method == HttpMethod.Put)
            return JsonResponse(HttpStatusCode.OK, NewEstablishment());
        if (path == "/api/v1/tenant/taxpayers/emission-points" && method == HttpMethod.Post)
            return JsonResponse(HttpStatusCode.Created, NewPoint());
        if (path == $"/api/v1/tenant/taxpayers/emission-points/{PointId}" && method == HttpMethod.Put)
            return JsonResponse(HttpStatusCode.OK, NewPoint());
        if (method == HttpMethod.Patch && path.EndsWith("/status", StringComparison.Ordinal))
            return JsonResponse(HttpStatusCode.OK, Branch(false));
        return JsonResponse(HttpStatusCode.NotFound, new { title = "No encontrado", status = 404 });
    }

    private static Taxpayer[] Taxpayers() =>
    [
        new(TaxpayerId, "1799999990001", "Razón social", "Comercial", "SociedadPrivada", true, false, null,
            "GENERAL", new DateOnly(2026, 1, 1), [NewEstablishment()]),
        new(Guid.NewGuid(), "0102030400001", "Persona demo", null, "PersonaNatural", false, false, null,
            null, new DateOnly(2026, 1, 1), []),
    ];

    private static Establishment NewEstablishment() =>
        new(EstablishmentId, "001", "Matriz", "Centro", BranchId, true, [NewPoint()]);

    private static EmissionPoint NewPoint() => new(PointId, "001", "Caja", true);

    private static Branch Branch(bool isActive) => new(BranchId, "MATRIZ", "Matriz", null, "Quito", isActive);

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            : this(request => Task.FromResult(responder(request)))
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request);
    }
}
