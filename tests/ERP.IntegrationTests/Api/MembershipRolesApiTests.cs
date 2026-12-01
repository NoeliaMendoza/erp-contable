using System.Net;
using System.Net.Http.Json;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Platform.Dtos;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class MembershipRolesApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ErpApiFactory _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _api = new ErpApiFactory(db);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Sin_permiso_no_puede_administrar_usuarios_ni_roles()
    {
        using var client = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/tenant/users", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/tenant/roles", Ct)).StatusCode);
    }

    [Fact]
    public async Task Empresa_solo_lista_sus_usuarios_y_roles()
    {
        using var andina = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var a = await andina.GetFromJsonAsync<List<TenantUserResponse>>("/api/v1/tenant/users", Ct);
        var b = await pacifico.GetFromJsonAsync<List<TenantUserResponse>>("/api/v1/tenant/users", Ct);
        Assert.Contains(a!, u => u.Email == DevelopmentSeeder.AnaEmail);
        Assert.DoesNotContain(a!, u => u.Email == DevelopmentSeeder.BrunoEmail);
        Assert.Single(a!, u => u.Email == DevelopmentSeeder.CarlaEmail);
        Assert.Contains(b!, u => u.Email == DevelopmentSeeder.BrunoEmail);
        Assert.DoesNotContain(b!, u => u.Email == DevelopmentSeeder.AnaEmail);
    }

    [Fact]
    public async Task Ultimo_administrador_no_puede_ser_suspendido()
    {
        using var client = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var users = await client.GetFromJsonAsync<List<TenantUserResponse>>("/api/v1/tenant/users", Ct);
        var bruno = users!.Single(u => u.Email == DevelopmentSeeder.BrunoEmail);
        var response = await client.PatchAsJsonAsync($"/api/v1/tenant/users/{bruno.MembershipId}/status", new SetMembershipStatusRequest(false), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("last_administrator", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rol_con_permiso_de_otro_modulo_se_puede_crear_y_asignar()
    {
        using var client = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var users = await client.GetFromJsonAsync<List<TenantUserResponse>>("/api/v1/tenant/users", Ct);
        var carla = users!.Single(u => u.Email == DevelopmentSeeder.CarlaEmail);
        var role = await client.PostAsJsonAsync("/api/v1/tenant/roles",
            new SaveRoleRequest("Control temporal", ["sales.customers.read", "inventory.products.read"]), Ct);
        Assert.Equal(HttpStatusCode.Created, role.StatusCode);
        var roleBody = (await role.Content.ReadFromJsonAsync<RoleResponse>(Ct))!;
        var assign = await client.PutAsJsonAsync($"/api/v1/tenant/users/{carla.MembershipId}/roles", new AssignRolesRequest([.. carla.RoleIds, roleBody.Id]), Ct);
        Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
    }

    [Fact]
    public async Task Rol_del_sistema_no_puede_modificarse()
    {
        using var client = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var roles = await client.GetFromJsonAsync<List<RoleResponse>>("/api/v1/tenant/roles", Ct);
        var administrator = roles!.Single(r => r.Name == "Administrador");
        var response = await client.PutAsJsonAsync($"/api/v1/tenant/roles/{administrator.Id}",
            new SaveRoleRequest("Administrador", []), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("system_role_immutable", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }
}
