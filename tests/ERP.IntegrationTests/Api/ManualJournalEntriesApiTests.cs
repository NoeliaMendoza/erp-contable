using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Dtos;
using Npgsql;

namespace ERP.IntegrationTests.Api;

/// <summary>
/// ACC-04 (#36): API de asientos manuales. Verifica permisos (`accounting.entries.post`),
/// partida doble, cuentas activas movibles de la empresa, período abierto, estabilidad del
/// identificador de operación ante reintentos, control de empresa/origen en servidor e inmutabilidad.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ManualJournalEntriesApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const string Url = "/api/v1/accounting/manual-entries";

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
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, 2037, Ct);
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_bruno, 2037, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _ana.Dispose();
        _bruno.Dispose();
        await _api.DisposeAsync();
    }

    private async Task<AccountResponse> CreateAccountAsync(
        HttpClient client, bool allowsPosting = true, bool isActive = true)
    {
        var code = "MJ" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        using var response = await client.PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest(code, "Cuenta manual " + code, "Asset", "Debit", null, allowsPosting), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var account = (await response.Content.ReadFromJsonAsync<AccountResponse>(Ct))!;
        if (!isActive)
        {
            using var status = await client.PatchAsJsonAsync($"/api/v1/accounts/{account.Id}/status", new { isActive = false }, Ct);
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        }

        return account;
    }

    private async Task<AccountingPeriodResponse> EnsurePeriodAsync(HttpClient client, int year, int month)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounting/periods", new { year, month }, Ct);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            return (await response.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
        }

        var list = await client.GetFromJsonAsync<ERP.BuildingBlocks.Paging.PagedResult<AccountingPeriodResponse>>(
            "/api/v1/accounting/periods?page=1&pageSize=100", Ct);
        return list!.Items.Single(p => p.Name == $"{year:D4}-{month:D2}");
    }

    private async Task EnsureClosedAsync(HttpClient client, Guid periodId)
    {
        using var response = await client.PostAsJsonAsync($"/api/v1/accounting/periods/{periodId}/close",
            new { reason = "Cierre para prueba" }, Ct);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var current = await client.GetFromJsonAsync<AccountingPeriodResponse>($"/api/v1/accounting/periods/{periodId}", Ct);
            Assert.Equal("Closed", current!.Status);
        }
    }

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Asiento_manual_valido_se_contabiliza_inmutable_y_se_refleja_en_diario_y_balance()
    {
        var debit = await CreateAccountAsync(_ana);
        var credit = await CreateAccountAsync(_ana);
        var operationId = Guid.CreateVersion7();

        var request = new CreateManualJournalEntryRequest(
            operationId,
            new DateOnly(2037, 3, 15),
            "Reclasificación manual mensual",
            [
                new(debit.Code, 125.50m, 0m, "Debe manual"),
                new(credit.Code, 0m, 125.50m, "Haber manual"),
            ]);

        using var response = await _ana.PostAsJsonAsync(Url, request, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);

        var created = (await response.Content.ReadFromJsonAsync<ManualJournalEntryResponse>(Ct))!;
        Assert.False(created.AlreadyProcessed);
        Assert.Equal(operationId, created.OperationId);
        Assert.Equal("accounting", created.Entry.SourceModule);
        Assert.Equal("manual", created.Entry.SourceDocumentType);
        Assert.Equal(operationId, created.Entry.SourceDocumentId);
        Assert.Equal("Posted", created.Entry.Status);
        Assert.Equal(125.50m, created.Entry.TotalDebit);
        Assert.Equal(125.50m, created.Entry.TotalCredit);

        var journalEntry = await _ana.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{created.Id}", Ct);
        Assert.Equal("Reclasificación manual mensual", journalEntry!.Description);

        var trial = await _ana.GetFromJsonAsync<TrialBalanceResponse>(
            "/api/v1/accounting/trial-balance?from=2037-03-01&to=2037-03-31", Ct);
        Assert.Equal(125.50m, Assert.Single(trial!.Items, l => l.Code == debit.Code).ClosingDebtorBalance);
        Assert.Equal(125.50m, Assert.Single(trial.Items, l => l.Code == credit.Code).ClosingCreditorBalance);

        // Los asientos contabilizados no se editan ni borran, y /api/v1/journal-entries sigue siendo solo lectura.
        using var putJournal = await _ana.PutAsJsonAsync($"/api/v1/journal-entries/{created.Id}", new { description = "Editado" }, Ct);
        using var deleteJournal = await _ana.DeleteAsync($"/api/v1/journal-entries/{created.Id}", Ct);
        using var postJournal = await _ana.PostAsJsonAsync("/api/v1/journal-entries", new { description = "Editado" }, Ct);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, putJournal.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, deleteJournal.StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, postJournal.StatusCode);
    }

    [Fact]
    public async Task No_permite_elegir_empresa_ni_suplantar_origen_de_otros_modulos()
    {
        var debit = await CreateAccountAsync(_ana);
        var credit = await CreateAccountAsync(_ana);
        var operationId = Guid.CreateVersion7();

        // El atacante intenta fijar tenantId de Pacífico y origen de Ventas desde el cuerpo JSON.
        var payload = new
        {
            tenantId = DevelopmentSeeder.TenantPacificoId,
            sourceModule = "sales",
            sourceDocumentType = "sale",
            sourceDocumentId = Guid.CreateVersion7(),
            idempotencyKey = "sales:spoofed",
            operationId,
            accountingDate = "2037-04-10",
            description = "Intento de suplantación",
            lines = new[]
            {
                new { accountCode = debit.Code, debit = 50m, credit = 0m, memo = "D" },
                new { accountCode = credit.Code, debit = 0m, credit = 50m, memo = "H" },
            },
        };

        using var response = await _ana.PostAsJsonAsync(Url, payload, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var created = (await response.Content.ReadFromJsonAsync<ManualJournalEntryResponse>(Ct))!;
        Assert.Equal("accounting", created.Entry.SourceModule);
        Assert.Equal("manual", created.Entry.SourceDocumentType);
        Assert.Equal(operationId, created.Entry.SourceDocumentId);

        // Quedó en Andina y no en Pacífico.
        using var inAndina = await _ana.GetAsync($"/api/v1/journal-entries/{created.Id}", Ct);
        using var inPacifico = await _bruno.GetAsync($"/api/v1/journal-entries/{created.Id}", Ct);
        Assert.Equal(HttpStatusCode.OK, inAndina.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, inPacifico.StatusCode);
    }

    [Fact]
    public async Task Rechaza_asientos_desbalanceados_incompletos_negativos_o_con_escala_invalida()
    {
        var a = await CreateAccountAsync(_ana);
        var b = await CreateAccountAsync(_ana);
        var date = new DateOnly(2037, 5, 10);

        using var unbalanced = await _ana.PostAsJsonAsync(Url,
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), date, "Descuadrado",
                [new(a.Code, 100m, 0m), new(b.Code, 0m, 90m)]), Ct);
        await AssertCodeAsync(unbalanced, HttpStatusCode.UnprocessableEntity, "journal_unbalanced");

        using var oneLine = await _ana.PostAsJsonAsync(Url,
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), date, "Una línea",
                [new(a.Code, 50m, 0m)]), Ct);
        await AssertCodeAsync(oneLine, HttpStatusCode.UnprocessableEntity, "journal_min_lines");

        using var negative = await _ana.PostAsJsonAsync(Url,
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), date, "Negativo",
                [new(a.Code, -10m, 0m), new(b.Code, 0m, 10m)]), Ct);
        await AssertCodeAsync(negative, HttpStatusCode.UnprocessableEntity, "journal_line_negative");

        using var bothSides = await _ana.PostAsJsonAsync(Url,
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), date, "Dos lados",
                [new(a.Code, 10m, 10m), new(b.Code, 10m, 10m)]), Ct);
        await AssertCodeAsync(bothSides, HttpStatusCode.UnprocessableEntity, "journal_line_side");

        using var badScale = await _ana.PostAsJsonAsync(Url,
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), date, "Tres decimales",
                [new(a.Code, 10.123m, 0m), new(b.Code, 0m, 10.123m)]), Ct);
        await AssertCodeAsync(badScale, HttpStatusCode.UnprocessableEntity, "journal_line_scale");

        using var emptyOperation = await _ana.PostAsJsonAsync(Url,
            new CreateManualJournalEntryRequest(Guid.Empty, date, "Sin operación",
                [new(a.Code, 10m, 0m), new(b.Code, 0m, 10m)]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, emptyOperation.StatusCode);
    }

    [Fact]
    public async Task Rechaza_lineas_nulas_con_400_y_sin_guardar_asiento()
    {
        var a = await CreateAccountAsync(_ana);
        var date = new DateOnly(2037, 9, 15);
        var mixedOp = Guid.CreateVersion7();
        var allNullOp = Guid.CreateVersion7();

        var mixedPayload = new
        {
            operationId = mixedOp,
            accountingDate = date,
            description = "Con línea nula",
            lines = new object?[] { null, new { accountCode = a.Code, debit = 25m, credit = 0m } },
        };
        var allNullPayload = new
        {
            operationId = allNullOp,
            accountingDate = date,
            description = "Todas las líneas nulas",
            lines = new object?[] { null, null },
        };

        using var mixedResponse = await _ana.PostAsJsonAsync(Url, mixedPayload, Ct);
        using var allNullResponse = await _ana.PostAsJsonAsync(Url, allNullPayload, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, mixedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, allNullResponse.StatusCode);

        var entries = await _ana.GetFromJsonAsync<ERP.BuildingBlocks.Paging.PagedResult<JournalEntryResponse>>(
            "/api/v1/journal-entries?from=2037-09-15&to=2037-09-15&pageSize=100", Ct);
        Assert.DoesNotContain(entries!.Items, e => e.SourceDocumentId == mixedOp || e.SourceDocumentId == allNullOp);
    }

    [Fact]
    public async Task Rechaza_cuentas_inactivas_de_grupo_inexistentes_o_de_otra_empresa()
    {
        var active = await CreateAccountAsync(_ana);
        var inactive = await CreateAccountAsync(_ana, isActive: false);
        var nonPostable = await CreateAccountAsync(_ana, allowsPosting: false);
        var foreign = await CreateAccountAsync(_bruno);
        var date = new DateOnly(2037, 6, 15);

        foreach (var badCode in new[] { inactive.Code, nonPostable.Code, "NO.EXISTE", foreign.Code })
        {
            using var response = await _ana.PostAsJsonAsync(Url,
                new CreateManualJournalEntryRequest(Guid.CreateVersion7(), date, "Cuenta inválida",
                    [new(active.Code, 25m, 0m), new(badCode, 0m, 25m)]), Ct);
            await AssertCodeAsync(response, HttpStatusCode.UnprocessableEntity, "posting_account_not_available");
        }
    }

    [Fact]
    public async Task Rechaza_periodo_inexistente_o_cerrado_en_asientos_nuevos()
    {
        var a = await CreateAccountAsync(_ana);
        var b = await CreateAccountAsync(_ana);

        // Año 2041 no tiene períodos creados.
        using var missingPeriod = await _ana.PostAsJsonAsync(Url,
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), new DateOnly(2041, 2, 10), "Sin período",
                [new(a.Code, 30m, 0m), new(b.Code, 0m, 30m)]), Ct);
        await AssertCodeAsync(missingPeriod, HttpStatusCode.UnprocessableEntity, "period_not_found");

        var closedPeriod = await EnsurePeriodAsync(_ana, 2038, 1);
        await EnsureClosedAsync(_ana, closedPeriod.Id);

        using var closed = await _ana.PostAsJsonAsync(Url,
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), new DateOnly(2038, 1, 15), "Período cerrado",
                [new(a.Code, 30m, 0m), new(b.Code, 0m, 30m)]), Ct);
        await AssertCodeAsync(closed, HttpStatusCode.UnprocessableEntity, "period_closed");
    }

    [Fact]
    public async Task Reintento_identico_devuelve_el_mismo_asiento_incluso_tras_cierre_y_contenido_distinto_da_409()
    {
        var a = await CreateAccountAsync(_ana);
        var b = await CreateAccountAsync(_ana);
        var period = await EnsurePeriodAsync(_ana, 2038, 4);
        var operationId = Guid.CreateVersion7();
        var request = new CreateManualJournalEntryRequest(
            operationId,
            new DateOnly(2038, 4, 20),
            "Asiento idempotente",
            [new(a.Code, 60m, 0m, "L1"), new(b.Code, 0m, 60m, "L2")]);

        using var first = await _ana.PostAsJsonAsync(Url, request, Ct);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var created = (await first.Content.ReadFromJsonAsync<ManualJournalEntryResponse>(Ct))!;
        Assert.False(created.AlreadyProcessed);

        // Se cierra el período: el reintento idéntico sigue resolviendo el asiento ya registrado.
        await EnsureClosedAsync(_ana, period.Id);

        using var retry = await _ana.PostAsJsonAsync(Url, request, Ct);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var repeated = (await retry.Content.ReadFromJsonAsync<ManualJournalEntryResponse>(Ct))!;
        Assert.True(repeated.AlreadyProcessed);
        Assert.Equal(created.Id, repeated.Id);

        var conflictRequest = request with { Description = "Contenido alterado" };
        using var conflict = await _ana.PostAsJsonAsync(Url, conflictRequest, Ct);
        await AssertCodeAsync(conflict, HttpStatusCode.Conflict, "posting_idempotency_conflict");
    }

    [Fact]
    public async Task Exige_sesion_empresa_y_permiso_accounting_entries_post()
    {
        var a = await CreateAccountAsync(_bruno);
        var b = await CreateAccountAsync(_bruno);
        var request = new CreateManualJournalEntryRequest(
            Guid.CreateVersion7(),
            new DateOnly(2037, 8, 1),
            "Control de permisos",
            [new(a.Code, 10m, 0m), new(b.Code, 0m, 10m)]);

        using var anonymous = _api.ClientFor(null);
        using var noTenant = _api.ClientFor(DevelopmentSeeder.BrunoEmail);
        using var readOnly = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);

        using var unauth = await anonymous.PostAsJsonAsync(Url, request, Ct);
        using var missingTenant = await noTenant.PostAsJsonAsync(Url, request, Ct);
        using var forbiddenDefault = await readOnly.PostAsJsonAsync(Url, request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenDefault.StatusCode);

        // Incluso con accounting.entries.read concedido, sin accounting.entries.post no puede contabilizar.
        await GrantEntriesReadAsync();
        try
        {
            using var trialAllowed = await readOnly.GetAsync("/api/v1/accounting/trial-balance?from=2037-08-01&to=2037-08-31", Ct);
            using var postStillForbidden = await readOnly.PostAsJsonAsync(Url, request, Ct);

            Assert.Equal(HttpStatusCode.OK, trialAllowed.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, postStillForbidden.StatusCode);
        }
        finally
        {
            await RevokeEntriesReadAsync();
        }
    }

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
            """, CancellationToken.None);

    private async Task ExecuteAsync(Guid tenantId, string sql, CancellationToken? cancellationToken = null)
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
        await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
    }
}
