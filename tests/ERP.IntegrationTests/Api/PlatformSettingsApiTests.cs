using System.Net;
using System.Net.Http.Json;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Platform.Dtos;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class PlatformSettingsApiTests(PostgresFixture db) : IAsyncLifetime
{
    private readonly ErpApiFactory _api = new(db);
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Admin_edita_empresa_y_consulta_evento_auditado()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        const string updatedName = "Comercial Andina PLAT04 S.A.";
        var update = await admin.PutAsJsonAsync("/api/v1/tenant/current",
            new UpdateTenantSettingsRequest(updatedName), Ct);

        Assert.True(update.StatusCode == HttpStatusCode.OK, await update.Content.ReadAsStringAsync(Ct));
        var current = await update.Content.ReadFromJsonAsync<CurrentTenantResponse>(cancellationToken: Ct);
        Assert.Equal(updatedName, current!.Name);

        var fromUtc = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"));
        var toUtc = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(1).ToString("O"));
        var events = await admin.GetFromJsonAsync<List<AuditEntryResponse>>(
            $"/api/v1/tenant/audit?fromUtc={fromUtc}&toUtc={toUtc}&actorUserId={DevelopmentSeeder.AnaId:D}&action=tenant.settings.updated", Ct);
        var audit = events!.First(e => e.Action == "tenant.settings.updated");
        Assert.Equal(DevelopmentSeeder.TenantAndinaId, audit.TenantId);
        Assert.Equal(DevelopmentSeeder.AnaId, audit.ActorUserId);
        Assert.Equal("tenant.settings.updated", audit.Action);
        Assert.Equal("tenant", audit.Reference);
    }

    [Fact]
    public async Task Usuario_sin_permisos_no_edita_empresa_ni_consulta_auditoria()
    {
        var readOnly = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        var update = await readOnly.PutAsJsonAsync("/api/v1/tenant/current",
            new UpdateTenantSettingsRequest("No autorizado"), Ct);
        var audit = await readOnly.GetAsync("/api/v1/tenant/audit", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, audit.StatusCode);
    }

    [Fact]
    public async Task Configuracion_y_auditoria_permanecen_aisladas_por_empresa()
    {
        var code = $"T{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var andina = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var create = await andina.PostAsJsonAsync("/api/v1/tenant/branches",
            new CreateBranchRequest(code, "Sucursal PLAT04", null, "Quito"), Ct);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var branch = await create.Content.ReadFromJsonAsync<BranchResponse>(cancellationToken: Ct);

        var suspend = await andina.PatchAsJsonAsync($"/api/v1/tenant/branches/{branch!.Id}/status",
            new SetBranchStatusRequest(false), Ct);
        Assert.True(suspend.StatusCode == HttpStatusCode.OK, await suspend.Content.ReadAsStringAsync(Ct));
        var updated = await suspend.Content.ReadFromJsonAsync<BranchResponse>(cancellationToken: Ct);
        Assert.False(updated!.IsActive);

        var andinaEvents = await andina.GetFromJsonAsync<List<AuditEntryResponse>>(
            "/api/v1/tenant/audit?action=branch.suspended", Ct);
        Assert.Contains(andinaEvents!, e => e.Reference == $"branch:{branch.Id:D}" && e.TenantId == DevelopmentSeeder.TenantAndinaId);

        var pacifico = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var pacificoEvents = await pacifico.GetFromJsonAsync<List<AuditEntryResponse>>(
            "/api/v1/tenant/audit?action=branch.suspended", Ct);
        Assert.DoesNotContain(pacificoEvents!, e => e.Reference == $"branch:{branch.Id:D}");
        var foreignRead = await pacifico.GetAsync($"/api/v1/tenant/branches/{branch.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
    }

    [Fact]
    public async Task Configuracion_invalida_se_rechaza()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var response = await admin.PutAsJsonAsync("/api/v1/tenant/current", new UpdateTenantSettingsRequest(" "), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Contribuyente_establecimientos_y_puntos_se_validan_y_auditan()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var taxpayers = await admin.GetFromJsonAsync<List<TaxpayerResponse>>("/api/v1/tenant/taxpayers", Ct);
        var taxpayer = Assert.Single(taxpayers!);
        var invalidTaxpayer = await admin.PutAsJsonAsync($"/api/v1/tenant/taxpayers/{taxpayer.Id}",
            new UpdateTaxpayerRequest("123", taxpayer.LegalName, taxpayer.TradeName, taxpayer.KeepsAccounting,
                taxpayer.IsWithholdingAgent, taxpayer.SpecialTaxpayerResolution, taxpayer.TaxRegimeCode), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidTaxpayer.StatusCode);

        var establishment = await admin.PostAsJsonAsync("/api/v1/tenant/taxpayers/establishments",
            new CreateEstablishmentRequest(taxpayer.Id, null, "987", "Establecimiento prueba", "Dirección ficticia"), Ct);
        Assert.Equal(HttpStatusCode.Created, establishment.StatusCode);
        var createdEstablishment = await establishment.Content.ReadFromJsonAsync<EstablishmentResponse>(cancellationToken: Ct);

        var point = await admin.PostAsJsonAsync("/api/v1/tenant/taxpayers/emission-points",
            new CreateEmissionPointRequest(createdEstablishment!.Id, "986", "Punto de prueba"), Ct);
        Assert.Equal(HttpStatusCode.Created, point.StatusCode);
        var createdPoint = await point.Content.ReadFromJsonAsync<EmissionPointResponse>(cancellationToken: Ct);
        var deactivate = await admin.PutAsJsonAsync($"/api/v1/tenant/taxpayers/emission-points/{createdPoint!.Id}",
            new UpdateEmissionPointRequest(createdPoint.Description, false), Ct);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        var inactivePoint = await deactivate.Content.ReadFromJsonAsync<EmissionPointResponse>(cancellationToken: Ct);
        Assert.False(inactivePoint!.IsActive);

        var pacifico = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var foreignTaxpayer = await pacifico.GetFromJsonAsync<List<TaxpayerResponse>>("/api/v1/tenant/taxpayers", Ct);
        var foreignCreation = await admin.PostAsJsonAsync("/api/v1/tenant/taxpayers/establishments",
            new CreateEstablishmentRequest(foreignTaxpayer!.Single().Id, null, "988", "No debe cruzar tenant", null), Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignCreation.StatusCode);
    }

    [Fact]
    public async Task Configuracion_tributaria_y_establecimientos_se_actualizan_con_auditoria_y_control_de_empresa()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var taxpayers = await admin.GetFromJsonAsync<List<TaxpayerResponse>>("/api/v1/tenant/taxpayers", Ct);
        var taxpayer = Assert.Single(taxpayers!);

        var taxpayerUpdate = await admin.PutAsJsonAsync($"/api/v1/tenant/taxpayers/{taxpayer.Id}",
            new UpdateTaxpayerRequest(taxpayer.Ruc, taxpayer.LegalName, taxpayer.TradeName,
                taxpayer.KeepsAccounting, taxpayer.IsWithholdingAgent, taxpayer.SpecialTaxpayerResolution, taxpayer.TaxRegimeCode), Ct);
        Assert.True(taxpayerUpdate.StatusCode == HttpStatusCode.OK, await taxpayerUpdate.Content.ReadAsStringAsync(Ct));
        var updatedTaxpayer = await taxpayerUpdate.Content.ReadFromJsonAsync<TaxpayerResponse>(cancellationToken: Ct);
        Assert.Equal(taxpayer.LegalName, updatedTaxpayer!.LegalName);

        var code = Random.Shared.Next(200, 800).ToString("D3");
        var createEstablishment = await admin.PostAsJsonAsync("/api/v1/tenant/taxpayers/establishments",
            new CreateEstablishmentRequest(taxpayer.Id, null, code, "Matriz PLAT04", "Dirección ficticia"), Ct);
        Assert.Equal(HttpStatusCode.Created, createEstablishment.StatusCode);
        var establishment = await createEstablishment.Content.ReadFromJsonAsync<EstablishmentResponse>(cancellationToken: Ct);

        var duplicateEstablishment = await admin.PostAsJsonAsync("/api/v1/tenant/taxpayers/establishments",
            new CreateEstablishmentRequest(taxpayer.Id, null, code, "Duplicado", null), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicateEstablishment.StatusCode);

        var updateEstablishment = await admin.PutAsJsonAsync($"/api/v1/tenant/taxpayers/establishments/{establishment!.Id}",
            new UpdateEstablishmentRequest(null, "Matriz actualizada", "Nueva dirección", false), Ct);
        Assert.True(updateEstablishment.StatusCode == HttpStatusCode.OK, await updateEstablishment.Content.ReadAsStringAsync(Ct));
        var inactive = await updateEstablishment.Content.ReadFromJsonAsync<EstablishmentResponse>(cancellationToken: Ct);
        Assert.False(inactive!.IsActive);

        var notFound = await admin.PutAsJsonAsync($"/api/v1/tenant/taxpayers/establishments/{Guid.NewGuid()}",
            new UpdateEstablishmentRequest(null, "No existe", null, true), Ct);
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        var events = await admin.GetFromJsonAsync<List<AuditEntryResponse>>(
            "/api/v1/tenant/audit?action=establishment.suspended", Ct);
        Assert.Contains(events!, e => e.Reference == $"establishment:{establishment.Id:D}"
            && e.TenantId == DevelopmentSeeder.TenantAndinaId);
    }

    [Fact]
    public async Task Punto_de_emision_se_actualiza_se_reactiva_y_rechaza_duplicados()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var taxpayers = await admin.GetFromJsonAsync<List<TaxpayerResponse>>("/api/v1/tenant/taxpayers", Ct);
        var taxpayer = Assert.Single(taxpayers!);
        var establishmentResponse = await admin.PostAsJsonAsync("/api/v1/tenant/taxpayers/establishments",
            new CreateEstablishmentRequest(taxpayer.Id, null, Random.Shared.Next(800, 987).ToString("D3"), "Para puntos", null), Ct);
        var establishment = await establishmentResponse.Content.ReadFromJsonAsync<EstablishmentResponse>(cancellationToken: Ct);
        var code = Random.Shared.Next(1, 1000).ToString("D3");

        var create = await admin.PostAsJsonAsync("/api/v1/tenant/taxpayers/emission-points",
            new CreateEmissionPointRequest(establishment!.Id, code, "Caja inicial"), Ct);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var point = await create.Content.ReadFromJsonAsync<EmissionPointResponse>(cancellationToken: Ct);

        var duplicate = await admin.PostAsJsonAsync("/api/v1/tenant/taxpayers/emission-points",
            new CreateEmissionPointRequest(establishment.Id, code, "Caja duplicada"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var deactivate = await admin.PutAsJsonAsync($"/api/v1/tenant/taxpayers/emission-points/{point!.Id}",
            new UpdateEmissionPointRequest("Caja actualizada", false), Ct);
        Assert.True(deactivate.StatusCode == HttpStatusCode.OK, await deactivate.Content.ReadAsStringAsync(Ct));
        Assert.False((await deactivate.Content.ReadFromJsonAsync<EmissionPointResponse>(cancellationToken: Ct))!.IsActive);

        var reactivate = await admin.PutAsJsonAsync($"/api/v1/tenant/taxpayers/emission-points/{point.Id}",
            new UpdateEmissionPointRequest("Caja actualizada", true), Ct);
        Assert.True(reactivate.StatusCode == HttpStatusCode.OK, await reactivate.Content.ReadAsStringAsync(Ct));
        Assert.True((await reactivate.Content.ReadFromJsonAsync<EmissionPointResponse>(cancellationToken: Ct))!.IsActive);

        var missing = await admin.PutAsJsonAsync($"/api/v1/tenant/taxpayers/emission-points/{Guid.NewGuid()}",
            new UpdateEmissionPointRequest("No existe", true), Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Filtro_de_rango_invertido_se_rechaza()
    {
        var admin = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var response = await admin.GetAsync(
            "/api/v1/tenant/audit?fromUtc=2026-12-02T00:00:00Z&toUtc=2026-12-01T00:00:00Z", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
