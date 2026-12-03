using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.Api.Security;
using ERP.DbMigrator;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ERP.IntegrationTests.Api;

/// <summary>
/// ACC-05 (#55): libro mayor por cuenta y rango inclusivo de fechas contra PostgreSQL real.
/// Verifica saldo anterior, orden cronológico estable, saldo acumulado paginado, cuentas inactivas
/// con histórico, reversos/devoluciones, ausencia de doble conteo en cuentas padre, conciliación con
/// el balance de comprobación, instantánea ante concurrencia, hora de Ecuador, aislamiento y permisos.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class GeneralLedgerApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const string Url = "/api/v1/accounting/ledger";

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
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, 2039, Ct);
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_bruno, 2039, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _ana.Dispose();
        _bruno.Dispose();
        await _api.DisposeAsync();
    }

    private async Task<AccountResponse> CreateAccountAsync(
        HttpClient client, string kind = "Asset", string normalBalance = "Debit",
        Guid? parentId = null, bool allowsPosting = true)
    {
        var code = "GL" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        using var response = await client.PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest(code, "Cuenta mayor " + code, kind, normalBalance, parentId, allowsPosting), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountResponse>(Ct))!;
    }

    private async Task<Guid> PostAsync(
        Guid tenantId, string sourceModule, string sourceType, Guid docId, DateOnly date, string description, params PostingLine[] lines)
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(tenantId, []);
        var service = scope.ServiceProvider.GetRequiredService<IAccountingPostingService>();
        var result = await service.PostAsync(
            new PostingRequest("gl:" + Guid.NewGuid().ToString("N"), sourceModule, sourceType, docId, date, description, lines),
            Ct);
        return result.JournalEntryId;
    }

    private async Task<GeneralLedgerResponse> GetAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync(Url + query, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GeneralLedgerResponse>(Ct))!;
    }

    [Fact]
    public async Task El_mayor_calcula_saldo_anterior_orden_cronologico_saldo_acumulado_y_concilia_con_balance()
    {
        var caja = await CreateAccountAsync(_ana, "Asset", "Debit");
        var ventas = await CreateAccountAsync(_ana, "Income", "Credit");

        var doc1 = Guid.CreateVersion7();
        var doc2 = Guid.CreateVersion7();
        var doc3 = Guid.CreateVersion7();

        // Antes del rango (< 2039-02-01): +100 en Caja y Ventas.
        await PostAsync(DevelopmentSeeder.TenantAndinaId, "sales", "sale", doc1, new DateOnly(2039, 1, 25),
            "Saldo previo", new(caja.Code, 100m, 0m, "Apertura"), new(ventas.Code, 0m, 100m));

        // Dentro de [2039-02-01, 2039-02-28]: +60 y luego -25.
        var entry2 = await PostAsync(DevelopmentSeeder.TenantAndinaId, "sales", "sale", doc2, new DateOnly(2039, 2, 1),
            "Venta día 1", new(caja.Code, 60m, 0m, "Cobro día 1"), new(ventas.Code, 0m, 60m));
        var entry3 = await PostAsync(DevelopmentSeeder.TenantAndinaId, "purchases", "receipt", doc3, new DateOnly(2039, 2, 28),
            "Pago día 28", new(ventas.Code, 25m, 0m), new(caja.Code, 0m, 25m, "Egreso"));

        // Después del rango (> 2039-02-28): no debe aparecer.
        await PostAsync(DevelopmentSeeder.TenantAndinaId, "sales", "sale", Guid.CreateVersion7(), new DateOnly(2039, 3, 1),
            "Fuera de rango", new(caja.Code, 500m, 0m), new(ventas.Code, 0m, 500m));

        var cajaLedger = await GetAsync(_ana, $"?accountId={caja.Id:D}&from=2039-02-01&to=2039-02-28");
        Assert.Equal(100m, cajaLedger.OpeningDebit);
        Assert.Equal(0m, cajaLedger.OpeningCredit);
        Assert.Equal(100m, cajaLedger.OpeningBalance);
        Assert.Equal(60m, cajaLedger.PeriodDebit);
        Assert.Equal(25m, cajaLedger.PeriodCredit);
        Assert.Equal(160m, cajaLedger.ClosingDebit);
        Assert.Equal(25m, cajaLedger.ClosingCredit);
        Assert.Equal(135m, cajaLedger.ClosingBalance);

        Assert.Equal(2, cajaLedger.Movements.TotalCount);
        Assert.Equal([entry2, entry3], cajaLedger.Movements.Items.Select(m => m.JournalEntryId));
        Assert.Equal([160m, 135m], cajaLedger.Movements.Items.Select(m => m.RunningBalance));
        Assert.Equal("sales", cajaLedger.Movements.Items[0].SourceModule);
        Assert.Equal(doc2, cajaLedger.Movements.Items[0].SourceDocumentId);

        // Conciliación exacta con el balance de comprobación.
        var trial = await _ana.GetFromJsonAsync<TrialBalanceResponse>(
            $"/api/v1/accounting/trial-balance?from=2039-02-01&to=2039-02-28&account={caja.Code}", Ct);
        var trialLine = Assert.Single(trial!.Items);
        Assert.Equal(trialLine.OpeningDebit, cajaLedger.OpeningDebit);
        Assert.Equal(trialLine.PeriodDebit, cajaLedger.PeriodDebit);
        Assert.Equal(trialLine.PeriodCredit, cajaLedger.PeriodCredit);
        Assert.Equal(trialLine.NaturalClosingBalance, cajaLedger.ClosingBalance);
    }

    [Fact]
    public async Task La_paginacion_del_mayor_conserva_todos_los_movimientos_sin_duplicados_y_con_saldo_acumulado_continuo()
    {
        var caja = await CreateAccountAsync(_ana, "Asset", "Debit");
        var contra = await CreateAccountAsync(_ana, "Equity", "Credit");

        await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", Guid.CreateVersion7(),
            new DateOnly(2039, 2, 10), "Inicial", new(caja.Code, 100m, 0m), new(contra.Code, 0m, 100m));

        var expectedIds = new List<Guid>();
        foreach (var (day, debit, credit) in new[] { (1, 10m, 0m), (2, 20m, 0m), (3, 0m, 5m), (4, 15m, 0m), (5, 0m, 8m) })
        {
            expectedIds.Add(await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", Guid.CreateVersion7(),
                new DateOnly(2039, 3, day), $"Mov {day}", new(caja.Code, debit, credit), new(contra.Code, credit, debit)));
        }

        var page1 = await GetAsync(_ana, $"?accountId={caja.Id:D}&from=2039-03-01&to=2039-03-31&page=1&pageSize=2");
        var page2 = await GetAsync(_ana, $"?accountId={caja.Id:D}&from=2039-03-01&to=2039-03-31&page=2&pageSize=2");
        var page3 = await GetAsync(_ana, $"?accountId={caja.Id:D}&from=2039-03-01&to=2039-03-31&page=3&pageSize=2");

        Assert.Equal(5, page1.Movements.TotalCount);
        Assert.Equal(2, page1.Movements.Items.Count);
        Assert.Equal(2, page2.Movements.Items.Count);
        Assert.Single(page3.Movements.Items);

        var allRows = page1.Movements.Items.Concat(page2.Movements.Items).Concat(page3.Movements.Items).ToList();
        Assert.Equal(expectedIds, allRows.Select(r => r.JournalEntryId));
        Assert.Equal([110m, 130m, 125m, 140m, 132m], allRows.Select(r => r.RunningBalance));
        Assert.Equal(132m, page1.ClosingBalance);
        Assert.Equal(allRows[^1].RunningBalance, page3.ClosingBalance);
    }

    [Fact]
    public async Task Incluye_cuentas_inactivas_con_historico_reversos_devoluciones_y_no_duplica_cuentas_padre()
    {
        var padre = await CreateAccountAsync(_ana, "Asset", "Debit", allowsPosting: false);
        var hija = await CreateAccountAsync(_ana, "Asset", "Debit", parentId: padre.Id, allowsPosting: true);
        var caja = await CreateAccountAsync(_ana, "Asset", "Debit");

        // Compra 100 + devolución parcial 30 -> neto 70.
        var compraId = await PostAsync(DevelopmentSeeder.TenantAndinaId, "purchases", "receipt", Guid.CreateVersion7(),
            new DateOnly(2039, 4, 5), "Compra parcial", new(hija.Code, 100m, 0m), new(caja.Code, 0m, 100m));

        using (var scope = _api.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
            var posting = scope.ServiceProvider.GetRequiredService<IAccountingPostingService>();
            await posting.PostPurchaseReturnAsync(compraId, new DateOnly(2039, 4, 12), "Dev parcial", Guid.CreateVersion7(), 30m, Ct);

            var revOrigin = await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", Guid.CreateVersion7(),
                new DateOnly(2039, 4, 15), "Asiento reversado", new(hija.Code, 50m, 0m), new(caja.Code, 0m, 50m));
            await posting.ReverseAsync(revOrigin, new DateOnly(2039, 4, 20), "Reverso", "glrev:" + Guid.NewGuid().ToString("N"), Ct);
        }

        // Desactivar la cuenta hija: su histórico sigue visible en el mayor.
        using var patch = await _ana.PatchAsJsonAsync($"/api/v1/accounts/{hija.Id}/status", new { isActive = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);

        var hijaLedger = await GetAsync(_ana, $"?accountId={hija.Id:D}&from=2039-04-01&to=2039-04-30");
        Assert.False(hijaLedger.IsActive);
        Assert.Equal(4, hijaLedger.Movements.TotalCount);
        Assert.Equal(150m, hijaLedger.PeriodDebit);
        Assert.Equal(80m, hijaLedger.PeriodCredit);
        Assert.Equal(70m, hijaLedger.ClosingBalance);

        // El padre nunca suma los movimientos de la cuenta hija.
        var padreLedger = await GetAsync(_ana, $"?accountId={padre.Id:D}&from=2039-04-01&to=2039-04-30");
        Assert.Equal(0, padreLedger.Movements.TotalCount);
        Assert.Equal(0m, padreLedger.PeriodDebit);
        Assert.Equal(0m, padreLedger.ClosingBalance);
    }

    [Fact]
    public async Task Periodo_sin_movimientos_devuelve_cero_filas_conservando_saldo_anterior_y_final()
    {
        var cuenta = await CreateAccountAsync(_ana, "Asset", "Debit");
        var contra = await CreateAccountAsync(_ana, "Income", "Credit");

        await PostAsync(DevelopmentSeeder.TenantAndinaId, "sales", "sale", Guid.CreateVersion7(),
            new DateOnly(2039, 5, 10), "Antes de junio", new(cuenta.Code, 75m, 0m), new(contra.Code, 0m, 75m));

        var emptyMonth = await GetAsync(_ana, $"?accountId={cuenta.Id:D}&from=2039-06-01&to=2039-06-30");
        Assert.Equal(75m, emptyMonth.OpeningBalance);
        Assert.Equal(0m, emptyMonth.PeriodDebit);
        Assert.Equal(0m, emptyMonth.PeriodCredit);
        Assert.Equal(75m, emptyMonth.ClosingBalance);
        Assert.Equal(0, emptyMonth.Movements.TotalCount);
        Assert.Empty(emptyMonth.Movements.Items);
    }

    [Fact]
    public async Task Concurrencia_en_instantanea_unica_mantiene_totales_y_movimientos_consistentes()
    {
        var cuenta = await CreateAccountAsync(_ana, "Asset", "Debit");
        var contra = await CreateAccountAsync(_ana, "Income", "Credit");

        await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", Guid.CreateVersion7(),
            new DateOnly(2039, 7, 5), "Inicial julio", new(cuenta.Code, 50m, 0m), new(contra.Code, 0m, 50m));

        // Parte A: transacción propia RepeatableRead pausada antes de la lectura SQL -> no incluye el asiento concurrente.
        var reachedQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interceptor = new LedgerBarrierInterceptor(reachedQuery, resumeQuery);

        await using (var snapshotDb = CreateObservedContext(DevelopmentSeeder.TenantAndinaId, interceptor))
        {
            var service = new GeneralLedgerService(snapshotDb, new SharedTenantTransactionContext());
            var pending = service.GetAsync(
                new GeneralLedgerQuery(cuenta.Id, new DateOnly(2039, 7, 1), new DateOnly(2039, 7, 31)), Ct);

            await reachedQuery.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", Guid.CreateVersion7(),
                new DateOnly(2039, 7, 20), "Concurrente A", new(cuenta.Code, 40m, 0m), new(contra.Code, 0m, 40m));

            resumeQuery.SetResult();
            var before = await pending;
            Assert.Equal(1, before.Movements.TotalCount);
            Assert.Equal(50m, before.ClosingBalance);
        }

        // Parte B: transacción READ COMMITTED ya activa -> una sola consulta SQL lee totales y filas del mismo instante.
        await using (var activeTxDb = CreateObservedContext(DevelopmentSeeder.TenantAndinaId))
        {
            await using var readCommittedTx = await activeTxDb.Database.BeginTransactionAsync(Ct);
            _ = await activeTxDb.Accounts.AsNoTracking().CountAsync(Ct);

            await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", Guid.CreateVersion7(),
                new DateOnly(2039, 7, 25), "Concurrente B", new(cuenta.Code, 30m, 0m), new(contra.Code, 0m, 30m));

            var service = new GeneralLedgerService(activeTxDb, new SharedTenantTransactionContext());
            var after = await service.GetAsync(
                new GeneralLedgerQuery(cuenta.Id, new DateOnly(2039, 7, 1), new DateOnly(2039, 7, 31)), Ct);

            Assert.Equal(3, after.Movements.TotalCount);
            Assert.Equal(120m, after.ClosingBalance);
            Assert.Equal(120m, after.Movements.Items[^1].RunningBalance);
            await readCommittedTx.CommitAsync(Ct);
        }
    }

    [Fact]
    public async Task Valida_rango_cuenta_fechas_Ecuador_aislamiento_y_permisos()
    {
        var cuentaAndina = await CreateAccountAsync(_ana, "Asset", "Debit");
        var cuentaPacifico = await CreateAccountAsync(_bruno, "Asset", "Debit");

        // Rango invertido 422
        using var inverted = await _ana.GetAsync(Url + $"?accountId={cuentaAndina.Id:D}&from=2039-08-10&to=2039-08-01", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inverted.StatusCode);
        using var json = JsonDocument.Parse(await inverted.Content.ReadAsStringAsync(Ct));
        Assert.Equal("general_ledger_date_range_invalid", json.RootElement.GetProperty("code").GetString());

        // Falta accountId o solo una fecha -> 400
        using var missingAccount = await _ana.GetAsync(Url, Ct);
        using var singleDate = await _ana.GetAsync(Url + $"?accountId={cuentaAndina.Id:D}&from=2039-08-01", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingAccount.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, singleDate.StatusCode);

        // Cuenta ajena -> 404 (RLS)
        using var crossTenant = await _ana.GetAsync(Url + $"?accountId={cuentaPacifico.Id:D}&from=2039-08-01&to=2039-08-31", Ct);
        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);

        // Permisos 401/400/403
        using var anonymous = _api.ClientFor(null);
        using var noTenant = _api.ClientFor(DevelopmentSeeder.AnaEmail);
        using var sinPermiso = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url + $"?accountId={cuentaAndina.Id:D}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await noTenant.GetAsync(Url + $"?accountId={cuentaAndina.Id:D}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sinPermiso.GetAsync(Url + $"?accountId={cuentaPacifico.Id:D}", Ct)).StatusCode);

        // Hora local de Ecuador al omitir fechas (2026-12-01T01:00:00Z -> noviembre en Guayaquil).
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-01T01:00:00Z"));
        await using var customFactory = _api.WithWebHostBuilder(b =>
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock))));
        using var client = customFactory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthenticationSetup.DevelopmentUserHeader, DevelopmentSeeder.AnaEmail);
        client.DefaultRequestHeaders.Add(TenantResolutionMiddleware.TenantHeader, DevelopmentSeeder.TenantAndinaId.ToString());

        var defaulted = await client.GetFromJsonAsync<GeneralLedgerResponse>(Url + $"?accountId={cuentaAndina.Id:D}", Ct);
        Assert.Equal(new DateOnly(2026, 11, 1), defaulted!.From);
        Assert.Equal(new DateOnly(2026, 11, 30), defaulted.To);
    }

    private AccountingDbContext CreateObservedContext(Guid tenantId, params IInterceptor[] interceptors)
    {
        var session = new TenantSession();
        session.ConfirmTenant(tenantId, []);
        var builder = new DbContextOptionsBuilder<AccountingDbContext>();
        PersistenceRegistration.ConfigureNpgsql(builder, db.AppConnectionString, AccountingDbContext.Schema);
        var all = new IInterceptor[] { new TenantSessionInterceptor(session) }.Concat(interceptors).ToArray();
        builder.AddInterceptors(all);
        return new AccountingDbContext(builder.Options, session);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class LedgerBarrierInterceptor(
        TaskCompletionSource reachedQuery,
        TaskCompletionSource resumeQuery) : DbCommandInterceptor
    {
        private int _armed = 1;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("ordered_lines", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                reachedQuery.TrySetResult();
                await resumeQuery.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
