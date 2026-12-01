using System.Net;
using System.Net.Http.Json;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Platform.Dtos;
using Npgsql;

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

    [Fact]
    public async Task Catalogo_de_permisos_incluye_los_modulos_requeridos()
    {
        using var client = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var catalog = await client.GetFromJsonAsync<List<PlatformPermissionResponse>>("/api/v1/tenant/roles/permissions", Ct);

        Assert.Contains(catalog!, permission => permission.Module == "accounting");
        Assert.Contains(catalog!, permission => permission.Module == "sales");
        Assert.Contains(catalog!, permission => permission.Module == "purchases");
        Assert.Contains(catalog!, permission => permission.Module == "inventory");
    }

    [Fact]
    public async Task Invitacion_a_cuenta_existente_permite_suspender_y_reactivar()
    {
        using var pacifico = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var email = await CreateDirectoryUserAsync();
        var invited = await pacifico.PostAsJsonAsync("/api/v1/tenant/users", new InviteUserRequest(email), Ct);
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        var member = (await invited.Content.ReadFromJsonAsync<TenantUserResponse>(Ct))!;

        var duplicate = await pacifico.PostAsJsonAsync("/api/v1/tenant/users", new InviteUserRequest(email), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var suspended = await pacifico.PatchAsJsonAsync($"/api/v1/tenant/users/{member.MembershipId}/status", new SetMembershipStatusRequest(false), Ct);
        Assert.Equal(HttpStatusCode.OK, suspended.StatusCode);
        var reactivated = await pacifico.PatchAsJsonAsync($"/api/v1/tenant/users/{member.MembershipId}/status", new SetMembershipStatusRequest(true), Ct);
        Assert.Equal(HttpStatusCode.OK, reactivated.StatusCode);
    }

    [Fact]
    public async Task Validacion_de_invitacion_y_estado_rechaza_datos_invalidos()
    {
        using var client = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var invalidEmail = await client.PostAsJsonAsync("/api/v1/tenant/users", new InviteUserRequest("no-es-correo"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidEmail.StatusCode);

        var unknownUser = await client.PostAsJsonAsync("/api/v1/tenant/users", new InviteUserRequest("nobody@example.test"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknownUser.StatusCode);

        var missingStatus = await client.PatchAsJsonAsync($"/api/v1/tenant/users/{Guid.NewGuid()}/status", new SetMembershipStatusRequest(true), Ct);
        Assert.Equal(HttpStatusCode.NotFound, missingStatus.StatusCode);

        var missingIsActive = await client.PatchAsync($"/api/v1/tenant/users/{Guid.NewGuid()}/status",
            new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingIsActive.StatusCode);
    }

    [Fact]
    public async Task Roles_validan_nombre_permisos_duplicados_y_actualizacion()
    {
        using var client = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var invalidName = await client.PostAsJsonAsync("/api/v1/tenant/roles", new SaveRoleRequest(" ", []), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidName.StatusCode);

        var unknownPermission = await client.PostAsJsonAsync("/api/v1/tenant/roles",
            new SaveRoleRequest("Rol con permiso inválido", ["unknown.permission.read"]), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownPermission.StatusCode);

        var roleName = $"Control {Guid.NewGuid():N}";
        var created = await client.PostAsJsonAsync("/api/v1/tenant/roles",
            new SaveRoleRequest(roleName, ["sales.customers.read"]), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var role = (await created.Content.ReadFromJsonAsync<RoleResponse>(Ct))!;

        var duplicateName = await client.PostAsJsonAsync("/api/v1/tenant/roles",
            new SaveRoleRequest(roleName, []), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicateName.StatusCode);

        var unchangedPermission = await client.PutAsJsonAsync($"/api/v1/tenant/roles/{role.Id}",
            new SaveRoleRequest(roleName, ["sales.customers.read"]), Ct);
        Assert.Equal(HttpStatusCode.OK, unchangedPermission.StatusCode);
        Assert.Contains("sales.customers.read", (await unchangedPermission.Content.ReadFromJsonAsync<RoleResponse>(Ct))!.Permissions);

        var removePermission = await client.PutAsJsonAsync($"/api/v1/tenant/roles/{role.Id}", new SaveRoleRequest(roleName, []), Ct);
        Assert.Equal(HttpStatusCode.OK, removePermission.StatusCode);
        Assert.Empty((await removePermission.Content.ReadFromJsonAsync<RoleResponse>(Ct))!.Permissions);

        var missingRole = await client.PutAsJsonAsync($"/api/v1/tenant/roles/{Guid.NewGuid()}", new SaveRoleRequest(roleName, []), Ct);
        Assert.Equal(HttpStatusCode.NotFound, missingRole.StatusCode);
    }

    [Fact]
    public async Task No_se_puede_quitar_el_ultimo_rol_administrador_ni_asignar_roles_ajenos()
    {
        using var bruno = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        using var ana = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var pacificoUsers = await bruno.GetFromJsonAsync<List<TenantUserResponse>>("/api/v1/tenant/users", Ct);
        var brunoMembership = pacificoUsers!.Single(user => user.Email == DevelopmentSeeder.BrunoEmail);
        var removeAdmin = await bruno.PutAsJsonAsync($"/api/v1/tenant/users/{brunoMembership.MembershipId}/roles", new AssignRolesRequest([]), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, removeAdmin.StatusCode);

        var email = await CreateDirectoryUserAsync();
        var invited = await ana.PostAsJsonAsync("/api/v1/tenant/users", new InviteUserRequest(email), Ct);
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        var andinaMembership = (await invited.Content.ReadFromJsonAsync<TenantUserResponse>(Ct))!;

        var foreignRoles = await bruno.GetFromJsonAsync<List<RoleResponse>>("/api/v1/tenant/roles", Ct);
        var foreignRole = foreignRoles!.Single(role => role.Name == "Administrador");
        var foreignRoleAssignment = await ana.PutAsJsonAsync($"/api/v1/tenant/users/{andinaMembership.MembershipId}/roles",
            new AssignRolesRequest([foreignRole.Id]), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignRoleAssignment.StatusCode);

        var foreignMembership = await ana.PutAsJsonAsync($"/api/v1/tenant/users/{brunoMembership.MembershipId}/roles",
            new AssignRolesRequest([]), Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignMembership.StatusCode);
    }

    private async Task<string> CreateDirectoryUserAsync()
    {
        var email = $"plat02.{Guid.NewGuid():N}@example.test";
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO platform.users (id, email, display_name, is_active, created_at_utc)
            VALUES (@id, @email, @display_name, TRUE, @created_at_utc)
            """, connection);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("email", email);
        command.Parameters.AddWithValue("display_name", "Usuario de prueba");
        command.Parameters.AddWithValue("created_at_utc", DateTimeOffset.UtcNow);
        await command.ExecuteNonQueryAsync(Ct);
        return email;
    }
}
