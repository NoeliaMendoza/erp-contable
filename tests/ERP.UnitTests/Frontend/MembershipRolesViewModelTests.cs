using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class MembershipRolesViewModelTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Pantalla_carga_y_administra_usuarios_roles_y_permisos()
    {
        var membershipId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var requests = new List<(HttpMethod Method, string Path, string? Body)>();
        var handler = new StubHandler(async request =>
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync();
            var path = request.RequestUri!.AbsolutePath;
            requests.Add((request.Method, path, body));
            if (request.Method == HttpMethod.Get && path.EndsWith("/tenant/users", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, Array.Empty<TenantUser>());
            if (request.Method == HttpMethod.Get && path.EndsWith("/tenant/roles/permissions", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, new[] { new PlatformPermission("sales.customers.read", "sales", "Consultar clientes") });
            if (request.Method == HttpMethod.Get && path.EndsWith("/tenant/roles", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, Array.Empty<PlatformRole>());
            if (request.Method == HttpMethod.Post && path.EndsWith("/tenant/users", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.Created, new TenantUser(membershipId, userId, "ana@example.test", "Ana", "Active", []));
            if (request.Method == HttpMethod.Post && path.EndsWith("/tenant/roles", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.Created, new PlatformRole(roleId, "Ventas", false, ["sales.customers.read"]));
            if (request.Method == HttpMethod.Patch || request.Method == HttpMethod.Put)
                return JsonResponse(HttpStatusCode.OK, new { updated = true });
            return JsonResponse(HttpStatusCode.NotFound, new { title = "No encontrado", status = 404 });
        });
        var vm = CreateViewModel(handler, ["platform.users.manage", "platform.roles.manage"]);
        await WaitForIdleAsync(vm);

        Assert.True(vm.CanManageUsers);
        Assert.True(vm.CanManageRoles);
        Assert.Single(vm.Permissions);

        vm.Email = " ana@example.test ";
        await vm.InviteCommand.ExecuteAsync(null);
        Assert.Single(vm.Users);
        Assert.Equal(string.Empty, vm.Email);
        Assert.Contains("Se agregó", vm.SuccessMessage, StringComparison.Ordinal);

        var user = vm.Users.Single();
        await vm.ToggleStatusCommand.ExecuteAsync(user);
        Assert.Equal("Suspended", vm.Users.Single().Status);
        Assert.Equal("Acceso suspendido.", vm.SuccessMessage);

        // Los permisos se eligen marcando su descripción, agrupados por módulo.
        var group = Assert.Single(vm.PermissionGroups);
        Assert.Equal("Ventas", group.Name);
        var option = Assert.Single(group.Options);
        Assert.Equal("Consultar clientes", option.Description);
        vm.RoleName = "Ventas";
        option.IsSelected = true;
        Assert.Equal("1 permiso marcado", vm.SelectedPermissionText);
        await vm.SaveRoleCommand.ExecuteAsync(null);
        Assert.Single(vm.Roles);
        Assert.Equal(string.Empty, vm.RoleName);
        Assert.False(option.IsSelected);
        Assert.Equal(["sales.customers.read"], vm.Roles.Single().Permissions);
        var row = Assert.Single(vm.RoleRows);
        Assert.Equal("1 permiso en Ventas", row.Summary);
        Assert.Equal("Consultar clientes", row.Detail);
        Assert.DoesNotContain("sales.", row.Summary, StringComparison.Ordinal);
        var sentRole = Assert.Single(requests, request => request.Method == HttpMethod.Post && request.Path.EndsWith("/tenant/roles", StringComparison.Ordinal));
        Assert.Contains("sales.customers.read", sentRole.Body, StringComparison.Ordinal);

        vm.SelectedUser = vm.Users.Single();
        vm.SelectedRole = vm.Roles.Single();
        await vm.AssignRoleCommand.ExecuteAsync(null);
        Assert.Contains(roleId, vm.Users.Single().RoleIds);
        Assert.Contains("asignado", vm.SuccessMessage, StringComparison.Ordinal);
        Assert.Contains(requests, request => request.Method == HttpMethod.Put && request.Path.EndsWith("/roles", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Recarga_fallida_conserva_los_datos_que_ya_estaban_en_pantalla()
    {
        var user = new TenantUser(Guid.NewGuid(), Guid.NewGuid(), "ana@example.test", "Ana", "Active", []);
        var role = new PlatformRole(Guid.NewGuid(), "Consulta", true, []);
        var failNextUsersRequest = false;
        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/tenant/users", StringComparison.Ordinal))
                return failNextUsersRequest
                    ? JsonResponse(HttpStatusCode.Forbidden, new { title = "Acceso denegado", detail = "Sin membresía", status = 403 })
                    : JsonResponse(HttpStatusCode.OK, new[] { user });
            if (request.Method == HttpMethod.Get && path.EndsWith("/tenant/roles/permissions", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, Array.Empty<PlatformPermission>());
            if (request.Method == HttpMethod.Get && path.EndsWith("/tenant/roles", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, new[] { role });
            return JsonResponse(HttpStatusCode.OK, new { updated = true });
        });
        var vm = CreateViewModel(handler, ["platform.users.manage", "platform.roles.manage"]);
        await WaitForIdleAsync(vm);

        failNextUsersRequest = true;
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Single(vm.Users);
        Assert.Equal(role.Id, vm.Roles.Single().Id);
        Assert.Equal("Sin membresía", vm.ErrorMessage);
    }

    [Fact]
    public async Task Formularios_incompletos_muestran_el_error_junto_al_campo_sin_llamar_a_la_api()
    {
        var writes = 0;
        var handler = new StubHandler(request =>
        {
            if (request.Method != HttpMethod.Get)
                writes++;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/tenant/roles/permissions", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, new[]
                {
                    new PlatformPermission("accounting.accounts.read", "accounting", "Consultar plan de cuentas"),
                    new PlatformPermission("treasury.banks.manage", "purchases", "Administrar cuentas bancarias"),
                });
            if (path.EndsWith("/tenant/roles", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, new[]
                {
                    new PlatformRole(Guid.NewGuid(), "Contador", false, ["accounting.accounts.read", "treasury.banks.manage"]),
                });
            return JsonResponse(HttpStatusCode.OK, Array.Empty<TenantUser>());
        });
        var vm = CreateViewModel(handler, ["platform.users.manage", "platform.roles.manage"]);
        await WaitForIdleAsync(vm);

        await vm.InviteCommand.ExecuteAsync(null);
        await vm.SaveRoleCommand.ExecuteAsync(null);
        await vm.AssignRoleCommand.ExecuteAsync(null);

        Assert.StartsWith("Escriba el correo", vm.EmailError, StringComparison.Ordinal);
        Assert.StartsWith("Escriba el nombre del rol", vm.RoleNameError, StringComparison.Ordinal);
        Assert.Equal("Marque al menos un permiso para el rol.", vm.PermissionsError);
        Assert.StartsWith("Seleccione el usuario", vm.AssignError, StringComparison.Ordinal);
        Assert.Equal(0, writes);
        Assert.Null(vm.ErrorMessage);

        // Tesorería aparece como módulo propio y el resumen nombra los módulos, no los códigos.
        Assert.Equal(["Contabilidad", "Tesorería"], vm.PermissionGroups.Select(g => g.Name));
        Assert.Equal("2 permisos en Contabilidad y Tesorería", vm.RoleRows.Single().Summary);

        vm.RoleName = "Auditor";
        vm.PermissionGroups[0].Options[0].IsSelected = true;
        Assert.Null(vm.RoleNameError);
        Assert.Null(vm.PermissionsError);
    }

    [Fact]
    public async Task Sin_permisos_no_muestra_administracion_ni_consulta_la_api()
    {
        var calls = 0;
        var handler = new StubHandler(_ =>
        {
            calls++;
            return JsonResponse(HttpStatusCode.OK, Array.Empty<TenantUser>());
        });
        var vm = CreateViewModel(handler, []);
        await WaitForIdleAsync(vm);

        Assert.False(vm.CanManageUsers);
        Assert.False(vm.CanManageRoles);
        Assert.Equal(0, calls);
    }

    private static MembershipRolesViewModel CreateViewModel(HttpMessageHandler handler, IReadOnlyList<string> permissions)
    {
        var session = new SessionState();
        session.SignIn("ana@example.test");
        session.SelectTenant(Guid.NewGuid(), "Demo");
        session.SetTenantDetails(permissions, ["platform"]);
        var client = new ErpApiClient(new HttpClient(new SessionHeadersHandler(session) { InnerHandler = handler })
        {
            BaseAddress = new Uri("https://api.test/"),
        });
        return new MembershipRolesViewModel(client, session);
    }

    private static async Task WaitForIdleAsync(MembershipRolesViewModel vm)
    {
        for (var attempt = 0; attempt < 100 && vm.IsBusy; attempt++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
    }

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
