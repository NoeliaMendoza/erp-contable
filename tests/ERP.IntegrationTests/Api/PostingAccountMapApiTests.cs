using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.DbMigrator;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ERP.IntegrationTests.Api;

/// <summary>
/// ACC-04 (primera parte de #36): configuración de cuentas por empresa y contrato de consulta.
/// Se ejecuta contra PostgreSQL real con el rol runtime, de modo que RLS y la FK compuesta se
/// comprueban de verdad y no solo en el modelo.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PostingAccountMapApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const string Url = "/api/v1/accounting/posting-accounts";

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
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, 2026, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _ana.Dispose();
        _bruno.Dispose();
        await _api.DisposeAsync();
    }

    /// <summary>
    /// Deja la configuración vacía antes de cada prueba. Solo toca datos del contenedor de pruebas
    /// y nunca asientos ni cuentas: así cada prueba parte de «sin configurar».
    /// </summary>
    private async Task ResetAsync(Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var context = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection, transaction);
        context.Parameters.AddWithValue("tenant", tenantId.ToString());
        await context.ExecuteNonQueryAsync(Ct);
        await using var clear = new NpgsqlCommand(
            "DELETE FROM accounting.posting_account_map WHERE tenant_id = @tenant", connection, transaction);
        clear.Parameters.AddWithValue("tenant", tenantId);
        await clear.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    private static SaveAccountRequest NewAccount(string code, bool allowsPosting = true) =>
        new(code, "Cuenta de configuración", "Asset", "Debit", null, allowsPosting);

    private async Task<AccountResponse> CreateAccountAsync(
        HttpClient client, bool allowsPosting = true, bool isActive = true)
    {
        var code = "M" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        using var response = await client.PostAsJsonAsync("/api/v1/accounts", NewAccount(code, allowsPosting), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var account = (await response.Content.ReadFromJsonAsync<AccountResponse>(Ct))!;
        if (!isActive)
        {
            using var status = await client.PatchAsJsonAsync($"/api/v1/accounts/{account.Id}/status", new { isActive = false }, Ct);
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        }

        return account;
    }

    private static async Task<IReadOnlyList<PostingAccountResponse>> ListAsync(HttpClient client)
    {
        var items = await client.GetFromJsonAsync<IReadOnlyList<PostingAccountResponse>>(Url, Ct);
        return items!;
    }

    private static PostingAccountResponse Row(IReadOnlyList<PostingAccountResponse> items, PostingAccountFunction function) =>
        Assert.Single(items, i => i.Function == function.ToString());

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(code, json.RootElement.GetProperty("code").GetString());
    }

    private async Task<PostingAccountResponse> AssignAsync(HttpClient client, PostingAccountFunction function, string code)
    {
        using var response = await client.PutAsJsonAsync($"{Url}/{function}", new { accountCode = code }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PostingAccountResponse>(Ct))!;
    }

    /// <summary>El contrato no tiene endpoint: se resuelve en un ámbito con la empresa ya confirmada.</summary>
    private async Task<T> AsTenantAsync<T>(Guid tenantId, Func<IPostingAccountMap, Task<T>> operation)
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(tenantId, []);
        return await operation(scope.ServiceProvider.GetRequiredService<IPostingAccountMap>());
    }

    [Fact]
    public async Task Sin_configuracion_la_consulta_lista_las_ocho_funciones_como_pendientes()
    {
        var items = await ListAsync(_ana);

        Assert.Equal(8, items.Count);
        Assert.Equal(
            Enum.GetNames<PostingAccountFunction>().Order(StringComparer.Ordinal),
            items.Select(i => i.Function).Order(StringComparer.Ordinal));
        Assert.All(items, item =>
        {
            Assert.Null(item.AccountId);
            Assert.Null(item.AccountCode);
            Assert.Null(item.AccountName);
            Assert.Null(item.UpdatedAtUtc);
            Assert.False(item.IsUsable);
        });
    }

    [Fact]
    public async Task Asignar_cambiar_y_quitar_una_funcion_funciona_y_queda_auditado()
    {
        var first = await CreateAccountAsync(_ana);
        var second = await CreateAccountAsync(_ana);

        var assigned = await AssignAsync(_ana, PostingAccountFunction.Cash, first.Code);
        Assert.Equal(first.Code, assigned.AccountCode);
        Assert.True(assigned.IsUsable);
        var afterAssign = Row(await ListAsync(_ana), PostingAccountFunction.Cash);
        Assert.Equal(first.Id, afterAssign.AccountId);
        Assert.Equal(first.Name, afterAssign.AccountName);
        Assert.NotNull(afterAssign.UpdatedAtUtc);

        // Cambiar la asignación: una función tiene una sola cuenta (clave única por empresa y función).
        var changed = await AssignAsync(_ana, PostingAccountFunction.Cash, second.Code);
        Assert.Equal(second.Code, changed.AccountCode);
        var (rows, updatedBy) = await ReadRawAsync(DevelopmentSeeder.TenantAndinaId, PostingAccountFunction.Cash);
        Assert.Equal(1, rows);
        Assert.Equal(DevelopmentSeeder.AnaId, updatedBy);

        // El código en minúsculas y con espacios se normaliza igual que en ACC-01.
        var normalized = await AssignAsync(_ana, PostingAccountFunction.Cash, " " + first.Code.ToLowerInvariant() + " ");
        Assert.Equal(first.Code, normalized.AccountCode);

        using var removed = await _ana.DeleteAsync($"{Url}/{PostingAccountFunction.Cash}", Ct);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var afterRemove = Row(await ListAsync(_ana), PostingAccountFunction.Cash);
        Assert.Null(afterRemove.AccountCode);
        Assert.False(afterRemove.IsUsable);

        // Quitar lo que no está configurado no inventa un éxito.
        using var again = await _ana.DeleteAsync($"{Url}/{PostingAccountFunction.Cash}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Cuenta_inexistente_inactiva_o_sin_movimientos_se_rechaza_con_422()
    {
        var inactive = await CreateAccountAsync(_ana, isActive: false);
        var noPosting = await CreateAccountAsync(_ana, allowsPosting: false);

        using var missing = await _ana.PutAsJsonAsync(
            $"{Url}/{PostingAccountFunction.Revenue}", new { accountCode = "NO-EXISTE-" + Guid.NewGuid().ToString("N")[..6] }, Ct);
        await AssertCodeAsync(missing, HttpStatusCode.UnprocessableEntity, "posting_account_not_available");

        using var disabled = await _ana.PutAsJsonAsync($"{Url}/{PostingAccountFunction.Revenue}", new { accountCode = inactive.Code }, Ct);
        await AssertCodeAsync(disabled, HttpStatusCode.UnprocessableEntity, "posting_account_not_postable");

        using var blocked = await _ana.PutAsJsonAsync($"{Url}/{PostingAccountFunction.Revenue}", new { accountCode = noPosting.Code }, Ct);
        await AssertCodeAsync(blocked, HttpStatusCode.UnprocessableEntity, "posting_account_not_postable");

        // Ningún rechazo deja la función configurada a medias.
        Assert.Null(Row(await ListAsync(_ana), PostingAccountFunction.Revenue).AccountCode);
    }

    [Fact]
    public async Task Funcion_desconocida_y_cuerpo_invalido_responden_400()
    {
        var account = await CreateAccountAsync(_ana);

        using var unknownFunction = await _ana.PutAsJsonAsync($"{Url}/Impuestos", new { accountCode = account.Code }, Ct);
        using var unknownDelete = await _ana.DeleteAsync($"{Url}/Impuestos", Ct);
        using var emptyBody = await _ana.PutAsJsonAsync($"{Url}/{PostingAccountFunction.Cash}", new { }, Ct);
        using var blankCode = await _ana.PutAsJsonAsync($"{Url}/{PostingAccountFunction.Cash}", new { accountCode = "   " }, Ct);
        using var spaced = await _ana.PutAsJsonAsync($"{Url}/{PostingAccountFunction.Cash}", new { accountCode = "con espacios" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, unknownFunction.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownDelete.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, emptyBody.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, blankCode.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, spaced.StatusCode);
    }

    [Fact]
    public async Task La_configuracion_de_una_empresa_no_se_ve_ni_se_asigna_desde_otra()
    {
        var mine = await CreateAccountAsync(_ana);
        var foreign = await CreateAccountAsync(_bruno);
        await AssignAsync(_ana, PostingAccountFunction.Inventory, mine.Code);

        // La empresa B no ve la configuración de A.
        Assert.Null(Row(await ListAsync(_bruno), PostingAccountFunction.Inventory).AccountCode);

        // Una cuenta de otra empresa no existe en el plan propio: no se puede asignar.
        using var cross = await _ana.PutAsJsonAsync(
            $"{Url}/{PostingAccountFunction.Revenue}", new { accountCode = foreign.Code }, Ct);
        await AssertCodeAsync(cross, HttpStatusCode.UnprocessableEntity, "posting_account_not_available");

        // Cada empresa configura la misma función con su propia cuenta, sin estorbarse.
        await AssignAsync(_bruno, PostingAccountFunction.Inventory, foreign.Code);
        Assert.Equal(mine.Code, Row(await ListAsync(_ana), PostingAccountFunction.Inventory).AccountCode);
        Assert.Equal(foreign.Code, Row(await ListAsync(_bruno), PostingAccountFunction.Inventory).AccountCode);

        // El contrato toma la empresa del contexto del servidor, no de un parámetro.
        var resolvedA = await AsTenantAsync(DevelopmentSeeder.TenantAndinaId,
            map => map.ResolveAsync([PostingAccountFunction.Inventory], Ct));
        var resolvedB = await AsTenantAsync(DevelopmentSeeder.TenantPacificoId,
            map => map.ResolveAsync([PostingAccountFunction.Inventory], Ct));
        Assert.Equal(mine.Code, resolvedA[PostingAccountFunction.Inventory]);
        Assert.Equal(foreign.Code, resolvedB[PostingAccountFunction.Inventory]);
    }

    [Fact]
    public async Task Permiso_de_lectura_no_autoriza_configurar_ni_quitar()
    {
        await GrantReadOnlyAsync();
        var account = await CreateAccountAsync(_bruno);
        await AssignAsync(_bruno, PostingAccountFunction.Cash, account.Code);
        using var reader = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);

        using var list = await reader.GetAsync(Url, Ct);
        using var assign = await reader.PutAsJsonAsync($"{Url}/{PostingAccountFunction.Revenue}", new { accountCode = account.Code }, Ct);
        using var remove = await reader.DeleteAsync($"{Url}/{PostingAccountFunction.Cash}", Ct);

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, assign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode);
        Assert.Equal(account.Code, Row(await ListAsync(_bruno), PostingAccountFunction.Cash).AccountCode);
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

    [Fact]
    public async Task ResolveAsync_enumera_en_un_solo_error_todas_las_funciones_que_faltan()
    {
        var cash = await CreateAccountAsync(_ana);
        await AssignAsync(_ana, PostingAccountFunction.Cash, cash.Code);

        var error = await Assert.ThrowsAsync<PostingAccountNotConfiguredException>(() =>
            AsTenantAsync(DevelopmentSeeder.TenantAndinaId, map => map.ResolveAsync(
                [PostingAccountFunction.Cash, PostingAccountFunction.Revenue, PostingAccountFunction.VatPayable], Ct)));

        Assert.Equal("posting_account_not_configured", error.Code);
        Assert.Contains("Revenue", error.Message, StringComparison.Ordinal);
        Assert.Contains("VatPayable", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Cash", error.Message, StringComparison.Ordinal);

        // Pedir solo lo configurado sí resuelve: el error no es del estado global de la empresa.
        var resolved = await AsTenantAsync(DevelopmentSeeder.TenantAndinaId,
            map => map.ResolveAsync([PostingAccountFunction.Cash], Ct));
        Assert.Equal(cash.Code, resolved[PostingAccountFunction.Cash]);
        Assert.True(resolved.Contains(PostingAccountFunction.Cash));
        Assert.False(resolved.Contains(PostingAccountFunction.Revenue));
    }

    [Fact]
    public async Task Una_cuenta_configurada_que_se_desactiva_deja_de_ser_utilizable()
    {
        var account = await CreateAccountAsync(_ana);
        await AssignAsync(_ana, PostingAccountFunction.AccountsReceivable, account.Code);
        using var disable = await _ana.PatchAsJsonAsync($"/api/v1/accounts/{account.Id}/status", new { isActive = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

        // La asignación no se borra sola: la pantalla muestra el código y avisa que no es utilizable.
        var row = Row(await ListAsync(_ana), PostingAccountFunction.AccountsReceivable);
        Assert.Equal(account.Code, row.AccountCode);
        Assert.False(row.IsUsable);
        Assert.False(row.IsActive);

        var error = await Assert.ThrowsAsync<PostingAccountNotConfiguredException>(() =>
            AsTenantAsync(DevelopmentSeeder.TenantAndinaId,
                map => map.ResolveAsync([PostingAccountFunction.AccountsReceivable], Ct)));
        Assert.Contains(account.Code, error.Message, StringComparison.Ordinal);

        var assignments = await AsTenantAsync(DevelopmentSeeder.TenantAndinaId, map => map.GetAllAsync(Ct));
        var assignment = Assert.Single(assignments, a => a.Function == PostingAccountFunction.AccountsReceivable);
        Assert.Equal(account.Code, assignment.AccountCode);
        Assert.False(assignment.IsUsable);
        Assert.Equal(8, assignments.Count);
    }

    [Fact]
    public async Task Cambiar_la_configuracion_no_altera_los_asientos_ya_contabilizados()
    {
        var cash = await CreateAccountAsync(_ana);
        var revenue = await CreateAccountAsync(_ana);
        await AssignAsync(_ana, PostingAccountFunction.Cash, cash.Code);
        await AssignAsync(_ana, PostingAccountFunction.Revenue, revenue.Code);

        var resolved = await AsTenantAsync(DevelopmentSeeder.TenantAndinaId, map => map.ResolveAsync(
            [PostingAccountFunction.Cash, PostingAccountFunction.Revenue], Ct));
        var key = "test:posting-map:" + Guid.NewGuid().ToString("N");
        var request = new PostingRequest(key, "sales", "invoice", Guid.CreateVersion7(),
            new DateOnly(2026, 3, 15), "Venta con cuentas configuradas",
            [
                new PostingLine(resolved[PostingAccountFunction.Cash], 20m, 0m),
                new PostingLine(resolved[PostingAccountFunction.Revenue], 0m, 20m),
            ]);
        var posted = await PostAsync(DevelopmentSeeder.TenantAndinaId, request);

        // Se cambia la configuración después de contabilizar.
        var otherCash = await CreateAccountAsync(_ana);
        await AssignAsync(_ana, PostingAccountFunction.Cash, otherCash.Code);

        var codes = await ReadEntryCodesAsync(DevelopmentSeeder.TenantAndinaId, key);
        Assert.Equal([cash.Code, revenue.Code], codes);

        // El reintento idempotente devuelve el asiento original sin volver a consultar el mapeo.
        var retry = await PostAsync(DevelopmentSeeder.TenantAndinaId, request);
        Assert.Equal(posted.JournalEntryId, retry.JournalEntryId);
        Assert.True(retry.AlreadyProcessed);
        Assert.Equal([cash.Code, revenue.Code], await ReadEntryCodesAsync(DevelopmentSeeder.TenantAndinaId, key));
    }

    private async Task<PostingResult> PostAsync(Guid tenantId, PostingRequest request)
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(tenantId, []);
        return await scope.ServiceProvider.GetRequiredService<IAccountingPostingService>().PostAsync(request, Ct);
    }

    private async Task<(int Rows, Guid? UpdatedBy)> ReadRawAsync(Guid tenantId, PostingAccountFunction function)
    {
        await using var connection = await OpenAsTenantAsync(tenantId);
        await using var command = new NpgsqlCommand("""
            SELECT count(*), max(updated_by::text)
            FROM accounting.posting_account_map
            WHERE tenant_id = @tenant AND function = @function
            """, connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("function", function.ToString());
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        var rows = (int)reader.GetInt64(0);
        var updatedBy = reader.IsDBNull(1) ? (Guid?)null : Guid.Parse(reader.GetString(1));
        return (rows, updatedBy);
    }

    private async Task<string[]> ReadEntryCodesAsync(Guid tenantId, string idempotencyKey)
    {
        await using var connection = await OpenAsTenantAsync(tenantId);
        await using var command = new NpgsqlCommand("""
            SELECT l.account_code
            FROM accounting.journal_entry_lines l
            JOIN accounting.journal_entries e ON e.id = l.journal_entry_id
            WHERE e.idempotency_key = @key
            ORDER BY l.line_number
            """, connection);
        command.Parameters.AddWithValue("key", idempotencyKey);
        var codes = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            codes.Add(reader.GetString(0));
        }

        return [.. codes];
    }

    /// <summary>Conexión del rol runtime con el contexto de empresa fijado para la sesión.</summary>
    private async Task<NpgsqlConnection> OpenAsTenantAsync(Guid tenantId)
    {
        var connection = new NpgsqlConnection(db.AppConnectionString);
        await connection.OpenAsync(Ct);
        await using var context = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, false)", connection);
        context.Parameters.AddWithValue("tenant", tenantId.ToString());
        await context.ExecuteNonQueryAsync(Ct);
        return connection;
    }

    /// <summary>Concede solo lectura del plan al rol «Consulta» del contenedor, sin tocar el seeder.</summary>
    private async Task GrantReadOnlyAsync()
    {
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var context = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection, transaction);
        context.Parameters.AddWithValue("tenant", DevelopmentSeeder.TenantPacificoId.ToString());
        await context.ExecuteNonQueryAsync(Ct);
        await using var grant = new NpgsqlCommand("""
            INSERT INTO platform.role_permissions (tenant_id, role_id, permission_code)
            SELECT tenant_id, id, 'accounting.accounts.read' FROM platform.roles
            WHERE name = 'Consulta'
            ON CONFLICT DO NOTHING
            """, connection, transaction);
        await grant.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }
}
