using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.BuildingBlocks.Paging;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Dtos;
using Npgsql;

namespace ERP.IntegrationTests.Api;

/// <summary>
/// ACC-04 (segunda entrega de #36): catálogo de períodos, historial y pantalla. Se ejecuta contra
/// PostgreSQL real con el rol runtime, de modo que RLS, la FK compuesta y la restricción de
/// exclusión que impide solapamientos se comprueban de verdad y no solo en el modelo.
/// </summary>
/// <remarks>
/// En esta etapa cerrar un período todavía no bloquea contabilizaciones; estas pruebas comprueban
/// el catálogo y su historial, no un rechazo de asientos.
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class AccountingPeriodApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const string Url = "/api/v1/accounting/periods";

    private ErpApiFactory _api = null!;
    private HttpClient _ana = null!;
    private HttpClient _bruno = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await AccountingSchemaPrerequisite.RequireAsync(db, Ct);
        _api = new ErpApiFactory(db);
        _ana = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        _bruno = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        await ResetAsync(DevelopmentSeeder.TenantAndinaId);
        await ResetAsync(DevelopmentSeeder.TenantPacificoId);
    }

    public async ValueTask DisposeAsync()
    {
        _ana.Dispose();
        _bruno.Dispose();
        await _api.DisposeAsync();
    }

    [Fact]
    public async Task La_extension_btree_gist_existe_y_la_restriccion_de_exclusion_quedo_creada()
    {
        // El EXCLUDE USING gist compara tenant_id por igualdad, que en gist solo existe con
        // btree_gist: si la migración no pudiera crear la extensión con el rol migrator, esta
        // prueba fallaría antes que cualquier otra cosa en producción.
        var extension = await ScalarAsync("SELECT count(*) FROM pg_extension WHERE extname = 'btree_gist'");
        var constraint = await ScalarAsync("""
            SELECT count(*) FROM pg_constraint
            WHERE conname = 'ex_accounting_periods_no_overlap' AND contype = 'x'
            """);
        var rls = await ScalarAsync("""
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'accounting'
              AND c.relname IN ('accounting_periods', 'accounting_period_events')
              AND c.relrowsecurity AND c.relforcerowsecurity
            """);

        Assert.Equal(1L, extension);
        Assert.Equal(1L, constraint);
        Assert.Equal(2L, rls);
    }

    [Fact]
    public async Task El_mes_se_crea_con_el_rango_natural_incluyendo_febrero_de_ano_bisiesto()
    {
        var febrero = await CreateAsync(_ana, 2032, 2);
        var abril = await CreateAsync(_ana, 2032, 4);

        Assert.Equal("2032-02", febrero.Name);
        Assert.Equal(new DateOnly(2032, 2, 1), febrero.StartDate);
        Assert.Equal(new DateOnly(2032, 2, 29), febrero.EndDate);
        Assert.Equal("Open", febrero.Status);
        Assert.Null(febrero.ClosedAtUtc);
        Assert.Equal(new DateOnly(2032, 4, 30), abril.EndDate);
    }

    [Theory]
    [InlineData(2032, 0)]
    [InlineData(2032, 13)]
    [InlineData(1999, 5)]
    [InlineData(2101, 5)]
    public async Task Un_ano_o_mes_fuera_de_rango_se_rechaza_sin_crear_nada(int year, int month)
    {
        using var response = await _ana.PostAsJsonAsync(Url, new { year, month }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty((await ListAsync(_ana)).Items);
    }

    [Fact]
    public async Task Repetir_un_mes_ya_creado_devuelve_conflicto_y_no_duplica()
    {
        await CreateAsync(_ana, 2033, 7);

        using var again = await _ana.PostAsJsonAsync(Url, new { year = 2033, month = 7 }, Ct);

        await AssertCodeAsync(again, HttpStatusCode.Conflict, "period_overlaps_existing");
        Assert.Single((await ListAsync(_ana)).Items);
    }

    [Fact]
    public async Task Un_periodo_que_solapa_un_rango_existente_se_rechaza()
    {
        // Rango arbitrario que cruza dos meses; solo se puede sembrar desde la base porque la API
        // crea meses naturales. Sirve para comprobar la restricción de exclusión, no solo el nombre.
        await SeedRangeAsync(DevelopmentSeeder.TenantAndinaId, "2034-Q1", new DateOnly(2034, 1, 10), new DateOnly(2034, 2, 10));

        using var response = await _ana.PostAsJsonAsync(Url, new { year = 2034, month = 2 }, Ct);

        await AssertCodeAsync(response, HttpStatusCode.Conflict, "period_overlaps_existing");
        Assert.Single((await ListAsync(_ana)).Items);
    }

    [Fact]
    public async Task Dos_altas_simultaneas_del_mismo_mes_dejan_un_solo_periodo()
    {
        var first = _ana.PostAsJsonAsync(Url, new { year = 2035, month = 3 }, Ct);
        var second = _ana.PostAsJsonAsync(Url, new { year = 2035, month = 3 }, Ct);
        using var a = await first;
        using var b = await second;

        var codes = new[] { a.StatusCode, b.StatusCode };
        Assert.Contains(HttpStatusCode.Created, codes);
        Assert.Contains(HttpStatusCode.Conflict, codes);
        var period = Assert.Single((await ListAsync(_ana)).Items);
        Assert.Equal("2035-03", period.Name);
        // Un solo evento de creación: no quedó historial huérfano del intento perdido.
        Assert.Single(await HistoryAsync(_ana, period.Id));
    }

    [Fact]
    public async Task La_generacion_anual_crea_doce_meses_y_al_repetirla_no_crea_ninguno()
    {
        var first = await GenerateYearAsync(_ana, 2036);
        var second = await GenerateYearAsync(_ana, 2036);

        Assert.Equal(12, first.Created);
        Assert.Equal(0, first.Skipped);
        Assert.Equal(12, first.Periods.Count);
        Assert.Equal(new DateOnly(2036, 1, 1), first.Periods[0].StartDate);
        Assert.Equal(new DateOnly(2036, 12, 31), first.Periods[11].EndDate);
        Assert.Equal(0, second.Created);
        Assert.Equal(12, second.Skipped);
        Assert.Equal(12, (await ListAsync(_ana, pageSize: 100)).TotalCount);
    }

    [Fact]
    public async Task Un_ano_a_medias_se_completa_sin_sobrescribir_ni_reabrir_lo_existente()
    {
        var mayo = await CreateAsync(_ana, 2037, 5);
        var cerrado = await CloseAsync(_ana, mayo.Id, "cierre del mes");

        var result = await GenerateYearAsync(_ana, 2037);

        Assert.Equal(11, result.Created);
        Assert.Equal(1, result.Skipped);
        var preserved = Assert.Single(result.Periods, p => p.Id == mayo.Id);
        Assert.Equal("Closed", preserved.Status);
        Assert.Equal("cierre del mes", preserved.LastReason);
        // Mismo instante de cierre: no se volvio a cerrar. Se comparan milisegundos porque
        // PostgreSQL guarda microsegundos y DateTimeOffset tiene mas resolucion.
        Assert.Equal(cerrado.ClosedAtUtc!.Value.ToUnixTimeMilliseconds(), preserved.ClosedAtUtc!.Value.ToUnixTimeMilliseconds());
        // El mes preexistente conserva su historial: no se volvió a crear ni se reabrió.
        Assert.Equal(2, (await HistoryAsync(_ana, mayo.Id)).Count);
    }

    [Fact]
    public async Task Si_un_mes_del_ano_choca_con_otro_rango_no_se_crea_ningun_periodo()
    {
        await SeedRangeAsync(DevelopmentSeeder.TenantAndinaId, "2038-cruce", new DateOnly(2038, 3, 15), new DateOnly(2038, 4, 20));

        using var response = await _ana.PostAsJsonAsync($"{Url}/generate-year", new { year = 2038 }, Ct);

        await AssertCodeAsync(response, HttpStatusCode.Conflict, "period_overlaps_existing");
        // Resultado todo o nada: ni enero, que no chocaba con nada, llegó a crearse.
        var period = Assert.Single((await ListAsync(_ana, pageSize: 100)).Items);
        Assert.Equal("2038-cruce", period.Name);
    }

    [Fact]
    public async Task El_cierre_y_la_reapertura_registran_motivo_usuario_y_fecha_en_el_historial()
    {
        var period = await CreateAsync(_ana, 2039, 1);

        var closed = await CloseAsync(_ana, period.Id, "cierre contable de enero");
        var reopened = await ReopenAsync(_ana, period.Id, "ajuste pedido por gerencia");
        var history = await HistoryAsync(_ana, period.Id);

        Assert.Equal("Closed", closed.Status);
        Assert.Equal("Open", reopened.Status);
        Assert.Equal("ajuste pedido por gerencia", reopened.LastReason);
        Assert.NotNull(reopened.ReopenedAtUtc);
        Assert.Equal(new[] { "Created", "Closed", "Reopened" }, history.Select(h => h.Action).ToArray());
        Assert.Equal(new string?[] { null, "cierre contable de enero", "ajuste pedido por gerencia" }, history.Select(h => h.Reason).ToArray());
        Assert.All(history, h => Assert.NotNull(h.ByUser));
        Assert.All(history, h => Assert.Equal(TimeSpan.Zero, h.AtUtc.Offset));
        Assert.True(history[0].AtUtc <= history[1].AtUtc && history[1].AtUtc <= history[2].AtUtc);
    }

    [Fact]
    public async Task El_cierre_admite_no_indicar_motivo()
    {
        var period = await CreateAsync(_ana, 2039, 2);

        var closed = await CloseAsync(_ana, period.Id, reason: null);

        Assert.Equal("Closed", closed.Status);
        Assert.Null(closed.LastReason);
        Assert.Equal("Closed", (await HistoryAsync(_ana, period.Id))[1].Action);
    }

    [Fact]
    public async Task Reabrir_sin_motivo_se_rechaza_y_el_periodo_sigue_cerrado()
    {
        var period = await CreateAsync(_ana, 2039, 3);
        await CloseAsync(_ana, period.Id, null);

        using var empty = await _ana.PostAsJsonAsync($"{Url}/{period.Id}/reopen", new { reason = "   " }, Ct);
        using var missing = await _ana.PostAsJsonAsync($"{Url}/{period.Id}/reopen", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("Closed", (await GetAsync(_ana, period.Id)).Status);
        Assert.Equal(2, (await HistoryAsync(_ana, period.Id)).Count);
    }

    [Fact]
    public async Task Las_transiciones_imposibles_devuelven_conflicto_y_el_periodo_inexistente_404()
    {
        var period = await CreateAsync(_ana, 2039, 4);

        using var reopenOpen = await _ana.PostAsJsonAsync($"{Url}/{period.Id}/reopen", new { reason = "no procede" }, Ct);
        await CloseAsync(_ana, period.Id, null);
        using var closeAgain = await _ana.PostAsJsonAsync($"{Url}/{period.Id}/close", new { }, Ct);
        using var missing = await _ana.PostAsJsonAsync($"{Url}/{Guid.CreateVersion7()}/close", new { }, Ct);
        using var missingHistory = await _ana.GetAsync($"{Url}/{Guid.CreateVersion7()}/history", Ct);

        await AssertCodeAsync(reopenOpen, HttpStatusCode.Conflict, "period_already_open");
        await AssertCodeAsync(closeAgain, HttpStatusCode.Conflict, "period_already_closed");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missingHistory.StatusCode);
    }

    [Fact]
    public async Task Dos_cierres_simultaneos_dejan_un_solo_evento_de_cierre()
    {
        var period = await CreateAsync(_ana, 2040, 6);

        var first = _ana.PostAsJsonAsync($"{Url}/{period.Id}/close", new { reason = "primero" }, Ct);
        var second = _ana.PostAsJsonAsync($"{Url}/{period.Id}/close", new { reason = "segundo" }, Ct);
        using var a = await first;
        using var b = await second;

        var codes = new[] { a.StatusCode, b.StatusCode };
        Assert.Contains(HttpStatusCode.OK, codes);
        Assert.Contains(HttpStatusCode.Conflict, codes);
        var history = await HistoryAsync(_ana, period.Id);
        Assert.Single(history, h => h.Action == "Closed");
        Assert.Equal("Closed", (await GetAsync(_ana, period.Id)).Status);
    }

    [Fact]
    public async Task Cada_empresa_ve_solo_sus_periodos_y_no_puede_cerrar_los_de_otra()
    {
        var andina = await CreateAsync(_ana, 2041, 1);
        var pacifico = await CreateAsync(_bruno, 2041, 1);

        using var cross = await _bruno.PostAsJsonAsync($"{Url}/{andina.Id}/close", new { }, Ct);
        using var crossRead = await _bruno.GetAsync($"{Url}/{andina.Id}", Ct);

        Assert.NotEqual(andina.Id, pacifico.Id);
        Assert.Equal(andina.Id, Assert.Single((await ListAsync(_ana)).Items).Id);
        Assert.Equal(pacifico.Id, Assert.Single((await ListAsync(_bruno)).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, crossRead.StatusCode);
        Assert.Equal("Open", (await GetAsync(_ana, andina.Id)).Status);
    }

    [Fact]
    public async Task El_listado_pagina_del_periodo_mas_reciente_al_mas_antiguo()
    {
        await GenerateYearAsync(_ana, 2042);

        var first = await ListAsync(_ana, page: 1, pageSize: 5);
        var last = await ListAsync(_ana, page: 3, pageSize: 5);

        Assert.Equal(12, first.TotalCount);
        Assert.Equal(5, first.Items.Count);
        Assert.Equal("2042-12", first.Items[0].Name);
        Assert.Equal("2042-08", first.Items[4].Name);
        Assert.Equal(2, last.Items.Count);
        Assert.Equal("2042-01", last.Items[1].Name);
    }

    [Fact]
    public async Task Consultar_reutiliza_el_permiso_del_libro_diario_y_administrar_exige_el_de_cierre()
    {
        // El rol «Consulta» NO trae accounting.entries.read en el catálogo actual; aquí se concede
        // solo en la base de pruebas para comprobar la reutilización del permiso, sin tocar el
        // seeder: cambiar el rol real es una decisión del equipo, no de esta entrega.
        var period = await CreateAsync(_bruno, 2043, 9);
        using var withoutPermission = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        using var listBefore = await withoutPermission.GetAsync(Url, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, listBefore.StatusCode);
        try
        {
            await GrantEntriesReadAsync();
            using var reader = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
            using var list = await reader.GetAsync(Url, Ct);
            using var history = await reader.GetAsync($"{Url}/{period.Id}/history", Ct);
            using var create = await reader.PostAsJsonAsync(Url, new { year = 2043, month = 10 }, Ct);
            using var close = await reader.PostAsJsonAsync($"{Url}/{period.Id}/close", new { }, Ct);
            using var generate = await reader.PostAsJsonAsync($"{Url}/generate-year", new { year = 2044 }, Ct);

            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.Equal(HttpStatusCode.OK, history.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, close.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, generate.StatusCode);
            Assert.Equal("Open", (await GetAsync(_bruno, period.Id)).Status);
        }
        finally
        {
            // El fixture se comparte con JournalApiTests: no dejar permisos que dependan del
            // orden de ejecución. Limpiar también si una aserción falla o se cancela la prueba.
            await RevokeEntriesReadAsync();
        }

        using var restoredReader = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        using var listAfter = await restoredReader.GetAsync(Url, Ct);
        using var journalAfter = await restoredReader.GetAsync("/api/v1/journal-entries", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, listAfter.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, journalAfter.StatusCode);
    }

    [Fact]
    public async Task Sin_sesion_sin_empresa_o_empresa_ajena_se_rechazan()
    {
        using var anonymous = _api.ClientFor(null);
        using var noTenant = _api.ClientFor(DevelopmentSeeder.AnaEmail);
        using var foreignTenant = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantPacificoId);

        using var unauthenticated = await anonymous.GetAsync(Url, Ct);
        using var missingTenant = await noTenant.GetAsync(Url, Ct);
        using var forbidden = await foreignTenant.GetAsync(Url, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    private async Task<AccountingPeriodResponse> CreateAsync(HttpClient client, int year, int month)
    {
        using var response = await client.PostAsJsonAsync(Url, new { year, month }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
    }

    private async Task<GenerateYearResponse> GenerateYearAsync(HttpClient client, int year)
    {
        using var response = await client.PostAsJsonAsync($"{Url}/generate-year", new { year }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GenerateYearResponse>(Ct))!;
    }

    private async Task<AccountingPeriodResponse> CloseAsync(HttpClient client, Guid id, string? reason)
    {
        using var response = await client.PostAsJsonAsync($"{Url}/{id}/close", new { reason }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
    }

    private async Task<AccountingPeriodResponse> ReopenAsync(HttpClient client, Guid id, string reason)
    {
        using var response = await client.PostAsJsonAsync($"{Url}/{id}/reopen", new { reason }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
    }

    private static async Task<AccountingPeriodResponse> GetAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<AccountingPeriodResponse>($"{Url}/{id}", Ct))!;

    private static async Task<PagedResult<AccountingPeriodResponse>> ListAsync(
        HttpClient client, int page = 1, int pageSize = 20) =>
        (await client.GetFromJsonAsync<PagedResult<AccountingPeriodResponse>>($"{Url}?page={page}&pageSize={pageSize}", Ct))!;

    private static async Task<IReadOnlyList<AccountingPeriodEventResponse>> HistoryAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<IReadOnlyList<AccountingPeriodEventResponse>>($"{Url}/{id}/history", Ct))!;

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    /// <summary>Deja ambas empresas sin períodos; el historial cae con ellos por la FK en cascada.</summary>
    private async Task ResetAsync(Guid tenantId) =>
        await ExecuteAsync(tenantId, "DELETE FROM accounting.accounting_periods WHERE tenant_id = @tenant");

    /// <summary>
    /// Siembra un rango arbitrario (no mensual) que la API no puede crear, para comprobar la
    /// restricción de exclusión frente a rangos que cruzan meses.
    /// </summary>
    private async Task SeedRangeAsync(Guid tenantId, string name, DateOnly start, DateOnly end) =>
        await ExecuteAsync(tenantId, """
            INSERT INTO accounting.accounting_periods
                (id, tenant_id, name, start_date, end_date, status, created_at_utc)
            VALUES (gen_random_uuid(), @tenant, @name, @start, @end, 'Open', now())
            """, command =>
        {
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("start", start);
            command.Parameters.AddWithValue("end", end);
        });

    private Task GrantEntriesReadAsync() =>
        ExecuteAsync(DevelopmentSeeder.TenantPacificoId, """
            INSERT INTO platform.role_permissions (tenant_id, role_id, permission_code)
            SELECT tenant_id, id, 'accounting.entries.read' FROM platform.roles
            WHERE name = 'Consulta' AND tenant_id = @tenant
            ON CONFLICT DO NOTHING
            """);

    private Task RevokeEntriesReadAsync() =>
        ExecuteAsync(DevelopmentSeeder.TenantPacificoId, """
            DELETE FROM platform.role_permissions
            WHERE tenant_id = @tenant AND permission_code = 'accounting.entries.read'
              AND role_id IN (SELECT id FROM platform.roles WHERE name = 'Consulta' AND tenant_id = @tenant)
            """, cancellationToken: CancellationToken.None);

    private async Task ExecuteAsync(
        Guid tenantId, string sql, Action<NpgsqlCommand>? parameters = null, CancellationToken? cancellationToken = null)
    {
        var token = cancellationToken ?? Ct;
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var context = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection, transaction);
        context.Parameters.AddWithValue("tenant", tenantId.ToString());
        await context.ExecuteNonQueryAsync(token);
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId);
        parameters?.Invoke(command);
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
