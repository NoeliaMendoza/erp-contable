using System.Net;
using System.Net.Http.Json;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Platform.Dtos;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ERP.IntegrationTests.Api;

/// <summary>
/// Registro de un emprendedor nuevo contra PostgreSQL real y la API con el rol runtime: crea su cuenta y su empresa,
/// inicia sesión con ella y queda como administrador de su empresa. Rechaza correos repetidos y RUC inválidos.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AccountRegistrationApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const string Password = "Emprende2026";

    private ErpApiFactory _api = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _api = new ErpApiFactory(db);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Emprendedor_crea_su_cuenta_y_su_empresa_y_entra_como_administrador()
    {
        var email = $"emprendedor-{Guid.NewGuid():N}@orvix.test";
        using var anonymous = Anonymous();

        using var created = await anonymous.PostAsJsonAsync("/account/register", new
        {
            displayName = "Rosa Emprendedora",
            email,
            password = Password,
            companyName = "Panadería La Espiga",
            ruc = ValidRuc(),
            city = "Santo Domingo",
        }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<Registered>(Ct);

        // Entra con el inicio de sesión normal y su empresa aparece con todos los permisos.
        var tokens = await new OidcTestClient(_api).LoginAsync(email, Password, Ct);
        using var me = OidcTestClient.Api(_api, tokens.AccessToken);
        var profile = await me.GetFromJsonAsync<MyProfileResponse>("/api/v1/me", Ct);
        var membership = Assert.Single(profile!.Memberships);
        Assert.Equal(body!.TenantId, membership.TenantId);
        Assert.Equal("Panadería La Espiga", membership.TenantName);

        using var tenant = OidcTestClient.Api(_api, tokens.AccessToken, body.TenantId);
        var current = await tenant.GetFromJsonAsync<CurrentTenantResponse>("/api/v1/tenant/current", Ct);
        Assert.Contains("platform.users.manage", current!.MyPermissions);
        Assert.Contains("sales.invoices.issue", current.MyPermissions);
        Assert.Contains("inventory", current.EnabledFeatures);

        // Los períodos contables del año quedan creados para empezar a trabajar.
        using var periods = await tenant.GetAsync("/api/v1/accounting/periods?pageSize=50", Ct);
        Assert.Equal(HttpStatusCode.OK, periods.StatusCode);
        var json = await periods.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"\"startDate\":\"{DateTime.UtcNow.Year}-01-01\"", json, StringComparison.Ordinal);
        Assert.Contains($"\"startDate\":\"{DateTime.UtcNow.Year}-12-01\"", json, StringComparison.Ordinal);

        // El mismo correo no se puede registrar dos veces.
        using var repeated = await anonymous.PostAsJsonAsync("/account/register", new
        {
            displayName = "Otra Persona",
            email,
            password = Password,
            companyName = "Otra empresa",
            ruc = ValidRuc(),
        }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
    }

    [Fact]
    public async Task Datos_invalidos_se_rechazan_con_un_mensaje_claro_y_no_crean_la_cuenta()
    {
        var email = $"invalido-{Guid.NewGuid():N}@orvix.test";
        using var anonymous = Anonymous();

        using var badRuc = await anonymous.PostAsJsonAsync("/account/register", new
        {
            displayName = "Luis Pruebas",
            email,
            password = Password,
            companyName = "Ferretería El Clavo",
            ruc = "1234567890001",
        }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badRuc.StatusCode);
        Assert.Contains("RUC", await badRuc.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        using var weak = await anonymous.PostAsJsonAsync("/account/register", new
        {
            displayName = "Luis Pruebas",
            email,
            password = "corta",
            companyName = "Ferretería El Clavo",
            ruc = ValidRuc(),
        }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak.StatusCode);

        // Nada quedó creado: el correo sigue libre para registrarse bien.
        var client = new OidcTestClient(_api);
        using var login = await client.SubmitDesktopAsync(email, Password, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    private HttpClient Anonymous() => _api.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost"),
    });

    /// <summary>RUC de persona natural válido: cédula de Pichincha con su dígito verificador (módulo 10) y «001».</summary>
    private static string ValidRuc()
    {
        var digits = new[] { 1, 7, Random.Shared.Next(0, 6), Random.Shared.Next(10), Random.Shared.Next(10), Random.Shared.Next(10),
            Random.Shared.Next(10), Random.Shared.Next(10), Random.Shared.Next(10) };
        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            var product = digits[i] * (i % 2 == 0 ? 2 : 1);
            sum += product > 9 ? product - 9 : product;
        }

        var check = (10 - (sum % 10)) % 10;
        return string.Concat(digits) + check + "001";
    }

    private sealed record Registered(Guid UserId, Guid TenantId, string Email, string CompanyName);
}
