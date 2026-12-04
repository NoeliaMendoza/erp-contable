using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.Api.Security;
using ERP.DbMigrator;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ERP.IntegrationTests.Api;

/// <summary>
/// ACC-05 (#55): estado de resultados y estado de situación financiera contra PostgreSQL real,
/// calculados desde <see cref="ITrialBalanceService"/>. Verifica clasificación por <c>AccountKind</c>
/// (no por nombre ni código), cuentas de naturaleza contraria, pérdidas, resultados anteriores sin
/// duplicar tras cierres, cuentas inactivas con histórico, reversos/devoluciones, ecuación contable
/// <c>Activo = Pasivo + Patrimonio</c>, hora local de Ecuador, aislamiento y permisos.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class FinancialStatementsApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const string BaseUrl = "/api/v1/accounting/statements";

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
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, 2040, Ct);
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_bruno, 2040, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _ana.Dispose();
        _bruno.Dispose();
        await _api.DisposeAsync();
    }

    private async Task<AccountResponse> CreateAccountAsync(
        HttpClient client, string name, string kind, string normalBalance,
        Guid? parentId = null, bool allowsPosting = true, string? prefix = null)
    {
        var code = (prefix ?? "FS") + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        using var response = await client.PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest(code, name, kind, normalBalance, parentId, allowsPosting), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountResponse>(Ct))!;
    }

    private async Task<Guid> PostAsync(Guid tenantId, DateOnly date, string description, params PostingLine[] lines)
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(tenantId, []);
        var service = scope.ServiceProvider.GetRequiredService<IAccountingPostingService>();
        var result = await service.PostAsync(
            new PostingRequest("fs:" + Guid.NewGuid().ToString("N"), "accounting", "manual", Guid.CreateVersion7(), date, description, lines),
            Ct);
        return result.JournalEntryId;
    }

    [Fact]
    public async Task Estados_clasifican_por_tipo_soportan_naturaleza_contraria_inactivas_y_perdidas_sin_doble_conteo()
    {
        // Nombres y códigos deliberadamente engañosos para confirmar clasificación exclusiva por Kind.
        var activoPadre = await CreateAccountAsync(_ana, "Grupo Activo", "Asset", "Debit", allowsPosting: false);
        var cajaConNombreIngreso = await CreateAccountAsync(_ana, "Ingreso aparente (es Activo)", "Asset", "Debit", parentId: activoPadre.Id, prefix: "Z9");
        var depreciacionAcumulada = await CreateAccountAsync(_ana, "Depreciación acumulada", "Asset", "Credit");
        var proveedorPasivo = await CreateAccountAsync(_ana, "Proveedor", "Liability", "Credit");
        var capital = await CreateAccountAsync(_ana, "Capital social", "Equity", "Credit");
        var ingresoInactivo = await CreateAccountAsync(_ana, "Ventas históricas", "Income", "Credit");
        var contraIngreso = await CreateAccountAsync(_ana, "Descuento en ventas", "Income", "Debit");
        var gastoConNombreCaja = await CreateAccountAsync(_ana, "Caja aparente (es Gasto)", "Expense", "Debit", prefix: "A0");

        var baselineBalance = await _ana.GetFromJsonAsync<BalanceSheetResponse>(BaseUrl + "/balance-sheet?asOf=2040-03-31", Ct);

        // Ejercicio previo (2039): utilidad previa +150 sin cierre manual.
        await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2039, 12, 10), "Operación previa",
            new(cajaConNombreIngreso.Code, 150m, 0m), new(ingresoInactivo.Code, 0m, 150m));

        // Febrero 2040 (ganancia +170): Ingreso 300 - Descuento 30 = 270; Gasto 100; Depreciación acumulada 20; Pasivo 80; Capital 400.
        await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2040, 2, 10), "Aporte y pasivo",
            new(cajaConNombreIngreso.Code, 480m, 0m),
            new(proveedorPasivo.Code, 0m, 80m),
            new(capital.Code, 0m, 400m));
        await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2040, 2, 15), "Ingresos y descuentos",
            new(cajaConNombreIngreso.Code, 270m, 0m),
            new(contraIngreso.Code, 30m, 0m),
            new(ingresoInactivo.Code, 0m, 300m));
        await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2040, 2, 20), "Gasto y depreciación",
            new(gastoConNombreCaja.Code, 100m, 0m),
            new(cajaConNombreIngreso.Code, 0m, 80m),
            new(depreciacionAcumulada.Code, 0m, 20m));

        // Desactivar cuenta de ingresos con histórico: debe conservarse en resultados.
        using var deactivate = await _ana.PatchAsJsonAsync($"/api/v1/accounts/{ingresoInactivo.Id}/status", new { isActive = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        // Marzo 2040 (pérdida -60): Gasto 60, Ingreso 0.
        await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2040, 3, 5), "Pérdida marzo",
            new(gastoConNombreCaja.Code, 60m, 0m),
            new(cajaConNombreIngreso.Code, 0m, 60m));

        var febIncome = await _ana.GetFromJsonAsync<IncomeStatementResponse>(BaseUrl + "/income-statement?from=2040-02-01&to=2040-02-29", Ct);
        Assert.Equal(270m, febIncome!.IncomeLines.Where(l => l.AccountId == ingresoInactivo.Id || l.AccountId == contraIngreso.Id).Sum(l => l.Amount));
        Assert.True(febIncome.IncomeLines.Single(l => l.AccountId == contraIngreso.Id).IsContraNature);
        Assert.False(febIncome.IncomeLines.Single(l => l.AccountId == ingresoInactivo.Id).IsActive);
        Assert.Equal(100m, Assert.Single(febIncome.ExpenseLines, l => l.AccountId == gastoConNombreCaja.Id).Amount);

        var marIncome = await _ana.GetFromJsonAsync<IncomeStatementResponse>(BaseUrl + "/income-statement?from=2040-03-01&to=2040-03-31", Ct);
        Assert.Equal(0m, marIncome!.TotalIncome);
        Assert.Equal(60m, marIncome.TotalExpenses);
        Assert.Equal(-60m, marIncome.NetIncome);
        Assert.True(marIncome.IsLoss);
        Assert.False(marIncome.IsProfit);

        // Situación financiera acumulada al 2040-03-31: Caja 760, Dep.Acum -20 => delta Activo +740; Pasivo +80; Capital +400; Prior +150; Corriente +110.
        var balance = await _ana.GetFromJsonAsync<BalanceSheetResponse>(BaseUrl + "/balance-sheet?asOf=2040-03-31", Ct);
        Assert.Equal(760m, Assert.Single(balance!.AssetLines, l => l.AccountId == cajaConNombreIngreso.Id).Amount);
        var contraLine = Assert.Single(balance.AssetLines, l => l.AccountId == depreciacionAcumulada.Id);
        Assert.Equal(-20m, contraLine.Amount);
        Assert.True(contraLine.IsContraNature);
        Assert.DoesNotContain(balance.AssetLines, l => l.AccountId == activoPadre.Id);

        Assert.Equal(baselineBalance!.TotalAssets + 740m, balance.TotalAssets);
        Assert.Equal(baselineBalance.TotalLiabilities + 80m, balance.TotalLiabilities);
        Assert.Equal(baselineBalance.EquityAccountsTotal + 400m, balance.EquityAccountsTotal);
        Assert.Equal(baselineBalance.PriorPeriodsNetResult + 150m, balance.PriorPeriodsNetResult);
        Assert.Equal(baselineBalance.CurrentPeriodNetResult + 110m, balance.CurrentPeriodNetResult);
        Assert.Equal(0m, balance.Difference);
        Assert.True(balance.IsBalanced);
    }

    [Fact]
    public async Task Evita_duplicar_resultados_cuando_se_cierra_un_ejercicio_previo_y_refleja_reversos()
    {
        var caja = await CreateAccountAsync(_ana, "Caja cierre", "Asset", "Debit");
        var ingreso = await CreateAccountAsync(_ana, "Ingresos cierre", "Income", "Credit");
        var gasto = await CreateAccountAsync(_ana, "Gastos cierre", "Expense", "Debit");
        var resultadosAcumulados = await CreateAccountAsync(_ana, "Resultados acumulados", "Equity", "Credit");

        var baseline = await _ana.GetFromJsonAsync<BalanceSheetResponse>(BaseUrl + "/balance-sheet?asOf=2040-04-30", Ct);

        // Año previo 2039: Ingreso 200, Gasto 80 (+120) y asiento de cierre del 31/12/2039 trasladando +120 a Patrimonio.
        await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2039, 11, 10), "Operación 2039",
            new(caja.Code, 200m, 0m), new(ingreso.Code, 0m, 200m));
        await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2039, 11, 15), "Gasto 2039",
            new(gasto.Code, 80m, 0m), new(caja.Code, 0m, 80m));
        await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2039, 12, 31), "Cierre ejercicio 2039",
            new(ingreso.Code, 200m, 0m),
            new(gasto.Code, 0m, 80m),
            new(resultadosAcumulados.Code, 0m, 120m));

        // Abril 2040: venta 90 luego reversada totalmente -> efecto neto 0 en resultado corriente.
        var ventaId = await PostAsync(DevelopmentSeeder.TenantAndinaId, new DateOnly(2040, 4, 5), "Venta luego reversada",
            new(caja.Code, 90m, 0m), new(ingreso.Code, 0m, 90m));
        using (var scope = _api.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
            await scope.ServiceProvider.GetRequiredService<IAccountingPostingService>()
                .ReverseAsync(ventaId, new DateOnly(2040, 4, 12), "Reverso total", "fsrev:" + Guid.NewGuid().ToString("N"), Ct);
        }

        var balance = await _ana.GetFromJsonAsync<BalanceSheetResponse>(BaseUrl + "/balance-sheet?asOf=2040-04-30", Ct);
        Assert.Equal(120m, Assert.Single(balance!.EquityLines, l => l.AccountId == resultadosAcumulados.Id).Amount);
        Assert.Equal(baseline!.EquityAccountsTotal + 120m, balance.EquityAccountsTotal);
        Assert.Equal(baseline.PriorPeriodsNetResult, balance.PriorPeriodsNetResult);     // No duplica +120
        Assert.Equal(baseline.CurrentPeriodNetResult, balance.CurrentPeriodNetResult);   // Reverso neto 0
        Assert.Equal(baseline.TotalEquity + 120m, balance.TotalEquity);
        Assert.True(balance.IsBalanced);
    }

    [Fact]
    public async Task Periodo_vacio_devuelve_ceros_y_valida_Ecuador_aislamiento_permisos_y_contratos()
    {
        var emptyIncome = await _ana.GetFromJsonAsync<IncomeStatementResponse>(BaseUrl + "/income-statement?from=2040-09-01&to=2040-09-30", Ct);
        Assert.Empty(emptyIncome!.IncomeLines);
        Assert.Empty(emptyIncome.ExpenseLines);
        Assert.Equal(0m, emptyIncome.TotalIncome);
        Assert.Equal(0m, emptyIncome.TotalExpenses);
        Assert.Equal(0m, emptyIncome.NetIncome);

        using var inverted = await _ana.GetAsync(BaseUrl + "/income-statement?from=2040-10-01&to=2040-09-01", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inverted.StatusCode);
        using var json = JsonDocument.Parse(await inverted.Content.ReadAsStringAsync(Ct));
        Assert.Equal("income_statement_date_range_invalid", json.RootElement.GetProperty("code").GetString());

        using var singleDate = await _ana.GetAsync(BaseUrl + "/income-statement?from=2040-09-01", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, singleDate.StatusCode);

        // Permisos y aislamiento
        var cashPac = await CreateAccountAsync(_bruno, "Caja Pacífico exclusiva", "Asset", "Debit");
        var eqPac = await CreateAccountAsync(_bruno, "Capital Pacífico", "Equity", "Credit");
        await PostAsync(DevelopmentSeeder.TenantPacificoId, new DateOnly(2040, 1, 10), "Solo Pacífico",
            new(cashPac.Code, 50m, 0m), new(eqPac.Code, 0m, 50m));

        var pacBalance = await _bruno.GetFromJsonAsync<BalanceSheetResponse>(BaseUrl + "/balance-sheet?asOf=2040-01-31", Ct);
        var andBalance = await _ana.GetFromJsonAsync<BalanceSheetResponse>(BaseUrl + "/balance-sheet?asOf=2040-01-31", Ct);
        Assert.Contains(pacBalance!.AssetLines, l => l.AccountId == cashPac.Id);
        Assert.DoesNotContain(andBalance!.AssetLines, l => l.AccountId == cashPac.Id);

        using var anonymous = _api.ClientFor(null);
        using var noTenant = _api.ClientFor(DevelopmentSeeder.AnaEmail);
        using var sinPermiso = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(BaseUrl + "/balance-sheet", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await noTenant.GetAsync(BaseUrl + "/balance-sheet", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sinPermiso.GetAsync(BaseUrl + "/income-statement", Ct)).StatusCode);

        // Fechas por defecto en hora de Ecuador + reutilización directa vía DI.
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-12-01T01:00:00Z"));
        await using var customFactory = _api.WithWebHostBuilder(b =>
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock))));
        using var client = customFactory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthenticationSetup.DevelopmentUserHeader, DevelopmentSeeder.AnaEmail);
        client.DefaultRequestHeaders.Add(TenantResolutionMiddleware.TenantHeader, DevelopmentSeeder.TenantAndinaId.ToString());

        var defIncome = await client.GetFromJsonAsync<IncomeStatementResponse>(BaseUrl + "/income-statement", Ct);
        var defBalance = await client.GetFromJsonAsync<BalanceSheetResponse>(BaseUrl + "/balance-sheet", Ct);
        Assert.Equal(new DateOnly(2026, 11, 1), defIncome!.From);
        Assert.Equal(new DateOnly(2026, 11, 30), defIncome.To);
        Assert.Equal(new DateOnly(2026, 11, 30), defBalance!.AsOfDate);

        using var scopeDi = _api.Services.CreateScope();
        scopeDi.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var contract = scopeDi.ServiceProvider.GetRequiredService<IFinancialStatementsService>();
        var diBalance = await contract.GetBalanceSheetAsync(new BalanceSheetQuery(new DateOnly(2040, 1, 31)), Ct);
        Assert.True(diBalance.IsBalanced);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
