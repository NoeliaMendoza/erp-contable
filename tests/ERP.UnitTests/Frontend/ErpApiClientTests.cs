using System.Net;
using System.Text;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class ErpApiClientTests
{
    [Fact]
    public async Task Envia_token_Bearer_y_empresa_seleccionada_sin_cabecera_de_desarrollo()
    {
        var session = new SessionState();
        var tenant = Guid.NewGuid();
        session.SelectTenant(tenant, "Demo");
        var tokens = new FakeTokens("token-a");
        HttpRequestMessage? captured = null;

        var client = CreateClient(session, req =>
        {
            captured = req;
            return Json(HttpStatusCode.OK, "[]");
        }, tokens);

        await client.GetBranchesAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Bearer", captured!.Headers.Authorization!.Scheme);
        Assert.Equal("token-a", captured.Headers.Authorization.Parameter);
        Assert.Equal(tenant.ToString(), captured.Headers.GetValues(SessionHeadersHandler.TenantHeader).Single());
        Assert.False(captured.Headers.Contains("X-Dev-User"));
    }

    [Fact]
    public async Task Sin_sesion_no_envia_Authorization()
    {
        HttpRequestMessage? captured = null;
        var client = CreateClient(new SessionState(), req =>
        {
            captured = req;
            return Json(HttpStatusCode.OK, "[]");
        }, new FakeTokens(null));

        await client.GetBranchesAsync(TestContext.Current.CancellationToken);

        Assert.Null(captured!.Headers.Authorization);
    }

    [Fact]
    public async Task Respuesta_401_avisa_una_vez_con_el_token_usado_y_no_reintenta()
    {
        var tokens = new FakeTokens("token-a");
        var calls = 0;
        var client = CreateClient(new SessionState(), _ =>
        {
            calls++;
            return Json(HttpStatusCode.Unauthorized, """{"title":"Unauthorized","status":401}""");
        }, tokens);

        var ex = await Assert.ThrowsAsync<ApiException>(() => client.GetMyProfileAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.Unauthorized, ex.Status);
        Assert.Equal(1, calls);
        Assert.Equal(["token-a"], tokens.Rejected);
    }

    [Fact]
    public async Task Traduce_ProblemDetails_de_validacion_a_mensaje_legible()
    {
        var client = CreateClient(new SessionState(), _ => Json(HttpStatusCode.BadRequest,
            """{"title":"One or more validation errors occurred.","status":400,"errors":{"Code":["El código solo admite letras, números y guiones."]}}"""));

        var ex = await Assert.ThrowsAsync<ApiException>(() =>
            client.CreateBranchAsync(new CreateBranch("x y", "n", null, null), TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.BadRequest, ex.Status);
        Assert.Contains("letras, números y guiones", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prohibido_muestra_el_detalle_del_servidor()
    {
        var client = CreateClient(new SessionState(), _ => Json(HttpStatusCode.Forbidden,
            """{"title":"Acceso denegado","status":403,"detail":"No tiene una membresía activa en la empresa seleccionada."}"""));

        var ex = await Assert.ThrowsAsync<ApiException>(() => client.GetCurrentTenantAsync(TestContext.Current.CancellationToken));

        Assert.Equal("No tiene una membresía activa en la empresa seleccionada.", ex.Message);
    }

    [Fact]
    public async Task Operaciones_de_usuarios_y_roles_usan_los_metodos_y_rutas_del_contrato()
    {
        var membershipId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var requests = new List<(HttpMethod Method, string Path, string? Body)>();
        var client = CreateClient(new SessionState(), request =>
        {
            requests.Add((request.Method, request.RequestUri!.AbsolutePath,
                request.Content?.ReadAsStringAsync().GetAwaiter().GetResult()));
            var responseBody = request.RequestUri.AbsolutePath switch
            {
                "/api/v1/tenant/users" when request.Method == HttpMethod.Get => "[]",
                "/api/v1/tenant/users" => $$"""{"membershipId":"{{membershipId}}","userId":"{{Guid.NewGuid()}}","email":"ana@example.test","displayName":"Ana","status":"Active","roleIds":[]}""",
                "/api/v1/tenant/roles" when request.Method == HttpMethod.Get => "[]",
                "/api/v1/tenant/roles/permissions" => "[]",
                _ => "{}",
            };
            return Json(HttpStatusCode.OK, responseBody);
        });

        _ = await client.GetTenantUsersAsync(TestContext.Current.CancellationToken);
        _ = await client.GetPlatformRolesAsync(TestContext.Current.CancellationToken);
        _ = await client.GetPlatformPermissionsAsync(TestContext.Current.CancellationToken);
        var invited = await client.InviteTenantUserAsync(new InviteTenantUser("ana@example.test"), TestContext.Current.CancellationToken);
        await client.SetMembershipStatusAsync(membershipId, false, TestContext.Current.CancellationToken);
        _ = await client.SavePlatformRoleAsync(null, new SavePlatformRole("Ventas", []), TestContext.Current.CancellationToken);
        _ = await client.SavePlatformRoleAsync(new PlatformRole(roleId, "Ventas", false, []), new SavePlatformRole("Ventas", []), TestContext.Current.CancellationToken);
        await client.AssignUserRolesAsync(membershipId, [roleId], TestContext.Current.CancellationToken);

        Assert.Equal(membershipId, invited.MembershipId);
        Assert.Contains(requests, item => item.Method == HttpMethod.Patch && item.Path.EndsWith($"/{membershipId}/status", StringComparison.Ordinal));
        Assert.Contains(requests, item => item.Method == HttpMethod.Post && item.Path == "/api/v1/tenant/roles");
        Assert.Contains(requests, item => item.Method == HttpMethod.Put && item.Path == $"/api/v1/tenant/roles/{roleId}");
        Assert.Contains(requests, item => item.Method == HttpMethod.Put && item.Path.EndsWith($"/{membershipId}/roles", StringComparison.Ordinal));
    }

    [Fact]
    public void Modelos_de_usuario_y_rol_exponen_texto_de_interfaz()
    {
        var user = new TenantUser(Guid.NewGuid(), Guid.NewGuid(), "ana@example.test", "Ana", "Active", []);
        Assert.Equal("Ana", user.ToString());
        Assert.Equal("Suspender acceso", user.ActionText);
        Assert.Equal("Reactivar acceso", (user with { Status = "Suspended" }).ActionText);
        Assert.Equal("Administración", new PlatformRole(Guid.NewGuid(), "Administración", false, []).ToString());
    }

    [Theory]
    [InlineData("Active", "Activo")]
    [InlineData("Suspended", "Suspendido")]
    [InlineData("Invited", "Invited")]
    public void Estado_del_usuario_se_muestra_en_espanol(string status, string expected)
    {
        var user = new TenantUser(Guid.NewGuid(), Guid.NewGuid(), "ana@example.test", "Ana", status, []);
        Assert.Equal(expected, user.StatusText);
    }

    [Fact]
    public void Permisos_del_rol_se_muestran_como_texto_legible()
    {
        Assert.Equal("Sin permisos", new PlatformRole(Guid.NewGuid(), "Vacío", false, []).PermissionsSummary);
        Assert.Equal("1 permiso: platform.audit.read",
            new PlatformRole(Guid.NewGuid(), "Auditor", false, ["platform.audit.read"]).PermissionsSummary);
        Assert.Equal("2 permisos: accounting.accounts.read, payroll.runs.read",
            new PlatformRole(Guid.NewGuid(), "Consulta", false, ["accounting.accounts.read", "payroll.runs.read"]).PermissionsSummary);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "", "El servidor no pudo completar la operación")]
    [InlineData(HttpStatusCode.Conflict, """{"title":"Conflict","status":409}""", "No se pudo completar la operación")]
    public async Task Error_sin_detalle_se_explica_sin_codigos_ni_ingles(HttpStatusCode status, string body, string expected)
    {
        var client = CreateClient(new SessionState(), _ => Json(status, body));

        var ex = await Assert.ThrowsAsync<ApiException>(() => client.GetBranchesAsync(TestContext.Current.CancellationToken));

        Assert.StartsWith(expected, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture), ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Conflict", ex.Message, StringComparison.Ordinal);
    }

    private static ErpApiClient CreateClient(
        SessionState session, Func<HttpRequestMessage, HttpResponseMessage> responder, IAccessTokenProvider? tokens = null)
    {
        var handler = new SessionHeadersHandler(session, tokens) { InnerHandler = new StubHandler(responder) };
        return new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class FakeTokens(string? token) : IAccessTokenProvider
    {
        public List<string> Rejected { get; } = [];

        public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken) => ValueTask.FromResult(token);

        public void ReportUnauthorized(string rejectedAccessToken) => Rejected.Add(rejectedAccessToken);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
