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
/// ACC-04 (#36): balance de comprobación por fechas inclusivas y cuenta, reutilizable por #55.
/// Verifica saldo inicial, movimientos del intervalo, saldo final, totales, conciliación con el libro
/// diario (incluidos reversos y devoluciones), períodos sin movimientos, aislamiento y permisos.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class TrialBalanceApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const string Url = "/api/v1/accounting/trial-balance";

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
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, 2036, Ct);
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_bruno, 2036, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _ana.Dispose();
        _bruno.Dispose();
        await _api.DisposeAsync();
    }

    private async Task<AccountResponse> CreateAccountAsync(
        HttpClient client, string kind = "Asset", string normalBalance = "Debit", bool allowsPosting = true)
    {
        var code = "TB" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        using var response = await client.PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest(code, "Cuenta balance " + code, kind, normalBalance, null, allowsPosting), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountResponse>(Ct))!;
    }

    private async Task<Guid> PostAsync(
        Guid tenantId, string sourceModule, string sourceType, DateOnly date, string description, params PostingLine[] lines)
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(tenantId, []);
        var service = scope.ServiceProvider.GetRequiredService<IAccountingPostingService>();
        var result = await service.PostAsync(
            new PostingRequest("tb:" + Guid.NewGuid().ToString("N"), sourceModule, sourceType, Guid.CreateVersion7(), date, description, lines),
            Ct);
        return result.JournalEntryId;
    }

    private async Task<TrialBalanceResponse> GetAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync(Url + query, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TrialBalanceResponse>(Ct))!;
    }

    [Fact]
    public async Task El_balance_calcula_saldo_inicial_movimientos_inclusivos_y_saldo_final_con_totales_cuadrados()
    {
        var caja = await CreateAccountAsync(_ana, "Asset", "Debit");
        var ventas = await CreateAccountAsync(_ana, "Income", "Credit");

        var baseline = await GetAsync(_ana, "?from=2036-02-01&to=2036-02-29");

        // 31/01 -> saldo inicial (< 2036-02-01)
        await PostAsync(DevelopmentSeeder.TenantAndinaId, "sales", "sale", new DateOnly(2036, 1, 31),
            "Saldo previo enero", new(caja.Code, 100m, 0m), new(ventas.Code, 0m, 100m));
        // 01/02 -> límite inferior inclusivo
        await PostAsync(DevelopmentSeeder.TenantAndinaId, "sales", "sale", new DateOnly(2036, 2, 1),
            "Inicio febrero", new(caja.Code, 50m, 0m), new(ventas.Code, 0m, 50m));
        // 29/02 (2036 es bisiesto) -> límite superior inclusivo con abono parcial en caja
        await PostAsync(DevelopmentSeeder.TenantAndinaId, "purchases", "receipt", new DateOnly(2036, 2, 29),
            "Cierre febrero", new(ventas.Code, 20m, 0m), new(caja.Code, 0m, 20m));
        // 01/03 -> fuera de rango (> to), no debe entrar ni en período ni en saldo final
        await PostAsync(DevelopmentSeeder.TenantAndinaId, "sales", "sale", new DateOnly(2036, 3, 1),
            "Movimiento marzo fuera", new(caja.Code, 500m, 0m), new(ventas.Code, 0m, 500m));

        var report = await GetAsync(_ana, "?from=2036-02-01&to=2036-02-29");

        var cajaLine = Assert.Single(report.Items, l => l.Code == caja.Code);
        Assert.Equal(100m, cajaLine.OpeningDebit);
        Assert.Equal(0m, cajaLine.OpeningCredit);
        Assert.Equal(100m, cajaLine.OpeningDebtorBalance);
        Assert.Equal(0m, cajaLine.OpeningCreditorBalance);
        Assert.Equal(50m, cajaLine.PeriodDebit);
        Assert.Equal(20m, cajaLine.PeriodCredit);
        Assert.Equal(150m, cajaLine.ClosingDebit);
        Assert.Equal(20m, cajaLine.ClosingCredit);
        Assert.Equal(130m, cajaLine.ClosingDebtorBalance);
        Assert.Equal(0m, cajaLine.ClosingCreditorBalance);
        Assert.Equal(130m, cajaLine.NaturalClosingBalance);

        var ventasLine = Assert.Single(report.Items, l => l.Code == ventas.Code);
        Assert.Equal(100m, ventasLine.OpeningCreditorBalance);
        Assert.Equal(20m, ventasLine.PeriodDebit);
        Assert.Equal(50m, ventasLine.PeriodCredit);
        Assert.Equal(130m, ventasLine.ClosingCreditorBalance);
        Assert.Equal(130m, ventasLine.NaturalClosingBalance);

        Assert.Equal(report.Totals.OpeningDebit, report.Totals.OpeningCredit);
        Assert.Equal(report.Totals.OpeningDebtorBalance, report.Totals.OpeningCreditorBalance);
        Assert.Equal(report.Totals.PeriodDebit, report.Totals.PeriodCredit);
        Assert.Equal(report.Totals.ClosingDebit, report.Totals.ClosingCredit);
        Assert.Equal(report.Totals.ClosingDebtorBalance, report.Totals.ClosingCreditorBalance);

        Assert.Equal(baseline.Totals.OpeningDebit + 100m, report.Totals.OpeningDebit);
        Assert.Equal(baseline.Totals.PeriodDebit + 70m, report.Totals.PeriodDebit);
        Assert.Equal(baseline.Totals.ClosingDebit + 170m, report.Totals.ClosingDebit);

        Assert.Equal(baseline.Reconciliation.EntriesBeforeFromCount + 1, report.Reconciliation.EntriesBeforeFromCount);
        Assert.Equal(baseline.Reconciliation.EntriesInPeriodCount + 2, report.Reconciliation.EntriesInPeriodCount);
        Assert.True(report.Reconciliation.IsBalanced);
    }

    [Fact]
    public async Task Incluye_reversos_totales_y_devoluciones_parciales_en_saldos_y_conciliacion()
    {
        var inventario = await CreateAccountAsync(_ana, "Asset", "Debit");
        var caja = await CreateAccountAsync(_ana, "Asset", "Debit");
        var banco = await CreateAccountAsync(_ana, "Asset", "Debit");

        var baseline = await GetAsync(_ana, "?from=2036-04-01&to=2036-04-30");

        // Compra en efectivo por 100 con devolución parcial de 40 -> neto 60.
        var compraId = await PostAsync(DevelopmentSeeder.TenantAndinaId, "purchases", "receipt",
            new DateOnly(2036, 4, 5), "Compra parcial",
            new(inventario.Code, 100m, 0m), new(caja.Code, 0m, 100m));

        using (var scope = _api.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
            var posting = scope.ServiceProvider.GetRequiredService<IAccountingPostingService>();
            await posting.PostPurchaseReturnAsync(
                compraId, new DateOnly(2036, 4, 12), "Devolución parcial", Guid.CreateVersion7(), 40m, Ct);
        }

        // Asiento manual/operativo por 75 con reverso total posterior -> neto 0.
        var asientoReversadoId = await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual",
            new DateOnly(2036, 4, 8), "Asiento luego reversado",
            new(banco.Code, 75m, 0m), new(caja.Code, 0m, 75m));

        using (var scope = _api.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
            var posting = scope.ServiceProvider.GetRequiredService<IAccountingPostingService>();
            await posting.ReverseAsync(
                asientoReversadoId, new DateOnly(2036, 4, 20), "Reverso total", "rev:" + Guid.NewGuid().ToString("N"), Ct);
        }

        var report = await GetAsync(_ana, "?from=2036-04-01&to=2036-04-30");

        var invLine = Assert.Single(report.Items, l => l.Code == inventario.Code);
        Assert.Equal(100m, invLine.PeriodDebit);
        Assert.Equal(40m, invLine.PeriodCredit);
        Assert.Equal(60m, invLine.ClosingDebtorBalance);

        var cajaLine = Assert.Single(report.Items, l => l.Code == caja.Code);
        Assert.Equal(115m, cajaLine.PeriodDebit);  // 40 devolución compra + 75 reverso total
        Assert.Equal(175m, cajaLine.PeriodCredit); // 100 compra + 75 asiento original
        Assert.Equal(60m, cajaLine.ClosingCreditorBalance);

        var bancoLine = Assert.Single(report.Items, l => l.Code == banco.Code);
        Assert.Equal(75m, bancoLine.PeriodDebit);
        Assert.Equal(75m, bancoLine.PeriodCredit);
        Assert.Equal(0m, bancoLine.ClosingDebtorBalance);
        Assert.Equal(0m, bancoLine.ClosingCreditorBalance);

        Assert.Equal(baseline.Reconciliation.EntriesInPeriodCount + 4, report.Reconciliation.EntriesInPeriodCount);
        Assert.Equal(baseline.Totals.PeriodDebit + 290m, report.Totals.PeriodDebit);
        Assert.True(report.Reconciliation.IsBalanced);
    }

    [Fact]
    public async Task Periodo_sin_movimientos_conserva_saldos_iniciales_y_permite_incluir_cuentas_en_cero()
    {
        var conSaldo = await CreateAccountAsync(_ana, "Asset", "Debit");
        var contrapartida = await CreateAccountAsync(_ana, "Equity", "Credit");
        var sinUso = await CreateAccountAsync(_ana, "Expense", "Debit");

        await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", new DateOnly(2036, 5, 10),
            "Movimiento previo a junio", new(conSaldo.Code, 85m, 0m), new(contrapartida.Code, 0m, 85m));

        // Junio 2036 sin movimientos propios, pero con saldo arrastrado de mayo.
        var soloConSaldo = await GetAsync(_ana, "?from=2036-06-01&to=2036-06-30");
        var saldoLine = Assert.Single(soloConSaldo.Items, l => l.Code == conSaldo.Code);
        Assert.Equal(85m, saldoLine.OpeningDebtorBalance);
        Assert.Equal(0m, saldoLine.PeriodDebit);
        Assert.Equal(0m, saldoLine.PeriodCredit);
        Assert.Equal(85m, saldoLine.ClosingDebtorBalance);
        Assert.DoesNotContain(soloConSaldo.Items, l => l.Code == sinUso.Code);
        Assert.Equal(0, soloConSaldo.Reconciliation.EntriesInPeriodCount);
        Assert.True(soloConSaldo.Reconciliation.IsBalanced);

        var conCeros = await GetAsync(_ana, "?from=2036-06-01&to=2036-06-30&includeZero=true");
        var zeroLine = Assert.Single(conCeros.Items, l => l.Code == sinUso.Code);
        Assert.Equal(0m, zeroLine.OpeningDebit);
        Assert.Equal(0m, zeroLine.PeriodDebit);
        Assert.Equal(0m, zeroLine.ClosingDebit);
    }

    [Fact]
    public async Task El_filtro_por_cuenta_limita_las_filas_pero_mantiene_conciliacion_global_y_el_contrato_es_reutilizable()
    {
        var cuentaA = await CreateAccountAsync(_ana, "Asset", "Debit");
        var cuentaB = await CreateAccountAsync(_ana, "Income", "Credit");

        await PostAsync(DevelopmentSeeder.TenantAndinaId, "sales", "sale", new DateOnly(2036, 7, 15),
            "Para filtro", new(cuentaA.Code, 45m, 0m), new(cuentaB.Code, 0m, 45m));

        var filtered = await GetAsync(_ana, $"?from=2036-07-01&to=2036-07-31&account={Uri.EscapeDataString(cuentaA.Code)}");
        var item = Assert.Single(filtered.Items);
        Assert.Equal(cuentaA.Code, item.Code);
        Assert.Equal(45m, filtered.Totals.PeriodDebit);
        Assert.Equal(0m, filtered.Totals.PeriodCredit);
        Assert.True(filtered.Reconciliation.IsBalanced);
        Assert.Equal(filtered.Reconciliation.LedgerTotals.PeriodDebit, filtered.Reconciliation.LedgerTotals.PeriodCredit);

        // El contrato ITrialBalanceService queda disponible en DI para el futuro #55.
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var contractService = scope.ServiceProvider.GetRequiredService<ITrialBalanceService>();
        var contractReport = await contractService.GetAsync(
            new TrialBalanceQuery(new DateOnly(2036, 7, 1), new DateOnly(2036, 7, 31), cuentaA.Code), Ct);
        var contractLine = Assert.Single(contractReport.Lines);
        Assert.Equal(item.ClosingDebtorBalance, contractLine.ClosingDebtorBalance);
        Assert.True(contractReport.Reconciliation.IsBalanced);
    }

    [Fact]
    public async Task Un_rango_invertido_responde_422_y_una_fecha_suelta_responde_400()
    {
        using var inverted = await _ana.GetAsync(Url + "?from=2036-09-01&to=2036-08-01", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inverted.StatusCode);
        using var json = JsonDocument.Parse(await inverted.Content.ReadAsStringAsync(Ct));
        Assert.Equal("trial_balance_date_range_invalid", json.RootElement.GetProperty("code").GetString());

        using var partial = await _ana.GetAsync(Url + "?from=2036-08-01", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);
    }

    [Fact]
    public async Task Cada_empresa_solo_ve_su_balance_y_exige_sesion_empresa_y_permiso()
    {
        var cuentaPacifico = await CreateAccountAsync(_bruno, "Asset", "Debit");
        var ingresoPacifico = await CreateAccountAsync(_bruno, "Income", "Credit");

        await PostAsync(DevelopmentSeeder.TenantPacificoId, "sales", "sale", new DateOnly(2036, 8, 10),
            "Solo Pacífico", new(cuentaPacifico.Code, 90m, 0m), new(ingresoPacifico.Code, 0m, 90m));

        var pac = await GetAsync(_bruno, "?from=2036-08-01&to=2036-08-31");
        Assert.Contains(pac.Items, l => l.Code == cuentaPacifico.Code);

        var andina = await GetAsync(_ana, "?from=2036-08-01&to=2036-08-31&includeZero=true");
        Assert.DoesNotContain(andina.Items, l => l.Code == cuentaPacifico.Code);

        using var anonymous = _api.ClientFor(null);
        using var noTenant = _api.ClientFor(DevelopmentSeeder.AnaEmail);
        using var sinPermiso = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);

        using var unauth = await anonymous.GetAsync(Url + "?from=2036-08-01&to=2036-08-31", Ct);
        using var missingTenant = await noTenant.GetAsync(Url + "?from=2036-08-01&to=2036-08-31", Ct);
        using var forbidden = await sinPermiso.GetAsync(Url + "?from=2036-08-01&to=2036-08-31", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missingTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Theory]
    [InlineData("2026-12-01T01:00:00Z", "2026-11-01", "2026-11-30")]
    [InlineData("2026-12-01T05:00:00Z", "2026-12-01", "2026-12-31")]
    [InlineData("2027-01-01T04:59:59Z", "2026-12-01", "2026-12-31")]
    [InlineData("2027-01-01T05:00:00Z", "2027-01-01", "2027-01-31")]
    public async Task Sin_parametros_de_fecha_el_controlador_usa_el_mes_local_de_Ecuador(
        string utcIso, string expectedFrom, string expectedTo)
    {
        var clock = new FixedTimeProvider(DateTimeOffset.Parse(utcIso));
        await using var customFactory = _api.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock))));
        using var client = customFactory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthenticationSetup.DevelopmentUserHeader, DevelopmentSeeder.AnaEmail);
        client.DefaultRequestHeaders.Add(TenantResolutionMiddleware.TenantHeader, DevelopmentSeeder.TenantAndinaId.ToString());

        var report = await client.GetFromJsonAsync<TrialBalanceResponse>(Url, Ct);

        Assert.Equal(DateOnly.Parse(expectedFrom), report!.From);
        Assert.Equal(DateOnly.Parse(expectedTo), report.To);
    }

    [Fact]
    public async Task La_consulta_devuelve_una_instantanea_coherente_cuando_se_confirma_un_asiento_concurrentemente()
    {
        var existingAccount = await CreateAccountAsync(_ana, "Asset", "Debit");
        var offsetAccount = await CreateAccountAsync(_ana, "Income", "Credit");

        // Parte A: transacción propia RepeatableRead pausada antes de ejecutar la lectura SQL.
        // Otra conexión crea una cuenta nueva y contabiliza un asiento durante la pausa; el reporte
        // debe conservar exactamente la instantánea anterior, sin mezclar cuentas, saldos ni conteos.
        var baseline = await GetAsync(_ana, "?from=2036-10-01&to=2036-10-31");
        var reachedQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interceptor = new SnapshotBarrierInterceptor(reachedQuery, resumeQuery);

        await using (var snapshotDb = CreateObservedContext(DevelopmentSeeder.TenantAndinaId, interceptor))
        {
            var snapshotService = new TrialBalanceService(snapshotDb, new SharedTenantTransactionContext());
            var pendingReport = snapshotService.GetAsync(
                new TrialBalanceQuery(new DateOnly(2036, 10, 1), new DateOnly(2036, 10, 31)), Ct);

            await reachedQuery.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            var concurrentNewAccount = await CreateAccountAsync(_ana, "Expense", "Debit");
            await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", new DateOnly(2036, 10, 10),
                "Asiento concurrente A", new(concurrentNewAccount.Code, 120m, 0m), new(offsetAccount.Code, 0m, 120m));

            resumeQuery.SetResult();
            var duringConcurrentCommit = await pendingReport;

            Assert.DoesNotContain(duringConcurrentCommit.Lines, l => l.Code == concurrentNewAccount.Code);
            Assert.Equal(baseline.Reconciliation.EntriesInPeriodCount, duringConcurrentCommit.Reconciliation.EntriesInPeriodCount);
            Assert.Equal(baseline.Totals.PeriodDebit, duringConcurrentCommit.Totals.PeriodDebit);
            Assert.True(duringConcurrentCommit.Reconciliation.IsBalanced);
        }

        // Parte B: llamada cuando ya existe una transacción activa (READ COMMITTED) que ejecutó una
        // consulta previa; otro proceso confirma cuenta nueva + asiento antes de llamar a TrialBalanceService.
        // Al ejecutarse en una sola consulta SQL, catálogo, saldos y conteo provienen del mismo instante.
        var afterFirstCommit = await GetAsync(_ana, "?from=2036-10-01&to=2036-10-31");
        await using (var activeTxDb = CreateObservedContext(DevelopmentSeeder.TenantAndinaId))
        {
            await using var readCommittedTx = await activeTxDb.Database.BeginTransactionAsync(Ct);
            _ = await activeTxDb.Accounts.AsNoTracking().CountAsync(Ct);

            var secondConcurrentAccount = await CreateAccountAsync(_ana, "Expense", "Debit");
            await PostAsync(DevelopmentSeeder.TenantAndinaId, "accounting", "manual", new DateOnly(2036, 10, 15),
                "Asiento concurrente B", new(secondConcurrentAccount.Code, 80m, 0m), new(existingAccount.Code, 0m, 80m));

            var service = new TrialBalanceService(activeTxDb, new SharedTenantTransactionContext());
            var report = await service.GetAsync(
                new TrialBalanceQuery(new DateOnly(2036, 10, 1), new DateOnly(2036, 10, 31)), Ct);

            var newLine = Assert.Single(report.Lines, l => l.Code == secondConcurrentAccount.Code);
            Assert.Equal(80m, newLine.PeriodDebit);
            Assert.Equal(afterFirstCommit.Reconciliation.EntriesInPeriodCount + 1, report.Reconciliation.EntriesInPeriodCount);
            Assert.Equal(afterFirstCommit.Totals.PeriodDebit + 80m, report.Totals.PeriodDebit);
            Assert.True(report.Reconciliation.IsBalanced);

            await readCommittedTx.CommitAsync(Ct);
        }
    }

    private AccountingDbContext CreateObservedContext(Guid tenantId, params IInterceptor[] interceptors)
    {
        var session = new TenantSession();
        session.ConfirmTenant(tenantId, []);
        var builder = new DbContextOptionsBuilder<AccountingDbContext>();
        PersistenceRegistration.ConfigureNpgsql(builder, db.AppConnectionString, AccountingDbContext.Schema);
        var allInterceptors = new IInterceptor[] { new TenantSessionInterceptor(session) }.Concat(interceptors).ToArray();
        builder.AddInterceptors(allInterceptors);
        return new AccountingDbContext(builder.Options, session);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SnapshotBarrierInterceptor(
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
            if (command.CommandText.Contains("WITH counts AS", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                reachedQuery.TrySetResult();
                await resumeQuery.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }
}
