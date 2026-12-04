using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.BuildingBlocks.Paging;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Sales.Dtos;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class CustomersApiTests(PostgresFixture db) : IAsyncLifetime
{
    private static readonly Guid Andina = DevelopmentSeeder.TenantAndinaId;
    private static readonly Guid Pacifico = DevelopmentSeeder.TenantPacificoId;
    private ErpApiFactory _api = null!;
    private HttpClient _ana = null!;
    private HttpClient _bruno = null!;
    private HttpClient _carlaPacifico = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string CreateCedula()
    {
        var digits = new int[10];
        digits[0] = 1;
        digits[1] = 7;
        digits[2] = Random.Shared.Next(0, 6);
        for (var index = 3; index < 9; index++)
        {
            digits[index] = Random.Shared.Next(0, 10);
        }

        var sum = 0;
        for (var index = 0; index < 9; index++)
        {
            var weighted = digits[index] * (index % 2 == 0 ? 2 : 1);
            sum += weighted > 9 ? weighted - 9 : weighted;
        }

        digits[9] = (10 - sum % 10) % 10;
        return string.Concat(digits);
    }

    public ValueTask InitializeAsync()
    {
        _api = new ErpApiFactory(db);
        _ana = _api.ClientFor(DevelopmentSeeder.AnaEmail, Andina);
        _bruno = _api.ClientFor(DevelopmentSeeder.BrunoEmail, Pacifico);
        _carlaPacifico = _api.ClientFor(DevelopmentSeeder.CarlaEmail, Pacifico);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Listado_con_clientes_responde_200_e_incluye_la_advertencia_de_identificacion()
    {
        // La empresa siempre tiene al menos un cliente: el listado no puede depender del orden de las pruebas.
        var number = CreateCedula();
        var created = await _ana.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("05", number, "Cliente para listar", null, null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var expected = (await created.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!;

        var response = await _ana.GetAsync($"/api/v1/customers?search={number}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = (await response.Content.ReadFromJsonAsync<PagedResult<CustomerResponse>>(Ct))!;
        var listed = Assert.Single(page.Items, c => c.Id == expected.Id);
        Assert.Equal(expected.IdentificationWarning, listed.IdentificationWarning);
    }

    [Fact]
    public async Task Cliente_se_crea_paginado_editado_y_desactivado()
    {
        var number = CreateCedula();
        var created = await _ana.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("05", number, "Cliente de prueba", "cliente@demo.local", "0991234567", "Quito"), Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var customer = (await created.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!;
        Assert.True(customer.IsActive);

        var updated = await _ana.PutAsJsonAsync($"/api/v1/customers/{customer.Id}",
            new SaveCustomerRequest("05", number, "Cliente actualizado", null, null, null), Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var status = await _ana.PatchAsJsonAsync($"/api/v1/customers/{customer.Id}/status",
            new ChangeCustomerStatusRequest(false), Ct);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.False((await status.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!.IsActive);
    }

    [Fact]
    public async Task Duplicado_responde_409_y_el_mismo_documento_en_otro_tenant_se_permite()
    {
        var number = CreateCedula();
        var request = new SaveCustomerRequest("05", number, "Cliente uno", null, null, null);
        var first = await _ana.PostAsJsonAsync("/api/v1/customers", request, Ct);
        var duplicate = await _ana.PostAsJsonAsync("/api/v1/customers", request, Ct);
        var other = await _bruno.PostAsJsonAsync("/api/v1/customers", request with { Name = "Cliente dos" }, Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
    }

    [Fact]
    public async Task Sin_sesion_responde_401_y_rol_solo_consulta_responde_403_al_escribir()
    {
        var unauthenticated = await _api.ClientFor(null).GetAsync("/api/v1/customers", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        var read = await _carlaPacifico.GetAsync("/api/v1/customers", Ct);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        var number = CreateCedula();
        var write = await _carlaPacifico.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("06", "P-" + number, "No permitido", null, null, null), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
    }

    [Fact]
    public async Task Id_de_cliente_de_otra_empresa_responde_404()
    {
        var number = CreateCedula();
        var created = await _bruno.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("05", number, "Cliente Pacífico", null, null, null), Ct);
        var customer = (await created.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!;

        var foreign = await _ana.GetAsync($"/api/v1/customers/{customer.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Theory]
    [InlineData("identificationType")]
    [InlineData("identificationNumber")]
    [InlineData("name")]
    public async Task Crear_cliente_exige_los_campos_obligatorios(string missing)
    {
        var request = new JsonObject
        {
            ["identificationType"] = "05",
            ["identificationNumber"] = "1234567890",
            ["name"] = "Cliente incompleto",
        };
        Assert.True(request.Remove(missing));

        using var response = await _ana.PostAsJsonAsync("/api/v1/customers", request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
