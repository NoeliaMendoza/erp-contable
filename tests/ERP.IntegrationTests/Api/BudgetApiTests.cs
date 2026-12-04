using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.BuildingBlocks.Domain;
using ERP.DbMigrator;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Data;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Accounting.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class BudgetApiTests(PostgresFixture database) : IAsyncLifetime
{
    private ErpApiFactory _api = null!;
    private HttpClient _ana = null!;
    private HttpClient _bruno = null!;
    private const string Centers = "/api/v1/accounting/cost-centers";
    private const string Budgets = "/api/v1/accounting/budgets";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await AccountingSchemaPrerequisite.RequireAsync(database, Ct);
        _api = new ErpApiFactory(database);
        _ana = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        _bruno = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
    }

    public async ValueTask DisposeAsync()
    {
        _ana.Dispose(); _bruno.Dispose(); await _api.DisposeAsync();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using (response)
        {
            Assert.True(response.StatusCode == expected, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
        }
    }

    private async Task<CostCenterResponse> CenterAsync(HttpClient? client = null, string? code = null) =>
        await ReadAsync<CostCenterResponse>(await (client ?? _ana).PostAsJsonAsync(Centers,
            new SaveCostCenterRequest(code ?? "CC" + Guid.NewGuid().ToString("N")[..8], "Centro de prueba"), Ct), HttpStatusCode.Created);

    private async Task<AccountResponse> AccountAsync(string kind = "Expense", string balance = "Debit", HttpClient? client = null) =>
        await ReadAsync<AccountResponse>(await (client ?? _ana).PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest("PRES" + Guid.NewGuid().ToString("N")[..8], "Cuenta de presupuesto", kind, balance, null, true), Ct), HttpStatusCode.Created);

    private async Task<BudgetLineResponse> PlanAsync(int year, int month, AccountResponse account, Guid? center, decimal amount) =>
        await ReadAsync<BudgetLineResponse>(await _ana.PutAsJsonAsync(Budgets,
            new SaveBudgetRequest(year, month, account.Id, center, amount), Ct));

    private async Task<ManualJournalEntryResponse> PostAsync(int year, int month, params CreateManualJournalLineRequest[] lines) =>
        await ReadAsync<ManualJournalEntryResponse>(await _ana.PostAsJsonAsync("/api/v1/accounting/manual-entries",
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), new DateOnly(year, month, 12), "Ejecución por centro", lines), Ct), HttpStatusCode.Created);

    [Fact]
    public async Task Centros_validan_codigo_por_empresa_baja_logica_auditoria_y_permisos()
    {
        var code = "a-" + Guid.NewGuid().ToString("N")[..8];
        var center = await CenterAsync(code: code);
        Assert.Equal(code.ToUpperInvariant(), center.Code);
        Assert.True(center.IsActive);
        Assert.NotEqual(default, center.CreatedAtUtc);
        using var duplicate = await _ana.PostAsJsonAsync(Centers, new SaveCostCenterRequest(code, "Duplicado"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var foreign = await CenterAsync(_bruno, code);
        using var missingCenterName = await _ana.PostAsJsonAsync(Centers, new { code = "INCOMPLETO" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingCenterName.StatusCode);
        using var cross = await _ana.GetAsync(Centers + $"/{foreign.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        using var crossWrite = await _ana.PutAsJsonAsync(Centers + $"/{foreign.Id}", new SaveCostCenterRequest(code, "Ajeno"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, crossWrite.StatusCode);
        var changed = await ReadAsync<CostCenterResponse>(await _ana.PutAsJsonAsync(Centers + $"/{center.Id}",
            new SaveCostCenterRequest(center.Code, "Administración"), Ct));
        Assert.Equal("Administración", changed.Name);
        Assert.NotNull(changed.UpdatedAtUtc);
        var inactive = await ReadAsync<CostCenterResponse>(await _ana.PatchAsJsonAsync(Centers + $"/{center.Id}/status", new { isActive = false }, Ct));
        Assert.False(inactive.IsActive);
        Assert.Equal(center.Id, (await _ana.GetFromJsonAsync<CostCenterResponse>(Centers + $"/{center.Id}", Ct))!.Id);
        var list = await _ana.GetFromJsonAsync<ERP.BuildingBlocks.Paging.PagedResult<CostCenterResponse>>(
            Centers + $"?search={code}&page=1&pageSize=1", Ct);
        Assert.Equal(center.Id, Assert.Single(list!.Items).Id);
        Assert.Equal(1, list.TotalCount);
        var activeList = await _ana.GetFromJsonAsync<ERP.BuildingBlocks.Paging.PagedResult<CostCenterResponse>>(
            Centers + $"?search={code}&isActive=true", Ct);
        Assert.Empty(activeList!.Items);
        await ReadAsync<CostCenterResponse>(await _ana.PatchAsJsonAsync(Centers + $"/{center.Id}/status", new { isActive = true }, Ct));
        using var invalid = await _ana.PatchAsJsonAsync(Centers + $"/{center.Id}/status", new { }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var viewer = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        using var forbidden = await viewer.GetAsync(Centers, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var anonymous = _api.ClientFor(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Budgets + "?year=2121", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync(Budgets + "?year=2121", Ct)).StatusCode);
    }

    [Fact]
    public async Task Presupuesto_y_ejecucion_cuadran_por_centros_meses_y_sin_centro_con_historico_inactivo()
    {
        const int year = 2097;
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, year, Ct);
        var revenue = await AccountAsync("Income", "Credit");
        var expense = await AccountAsync();
        var cash = await AccountAsync("Asset", "Debit");
        var a = await CenterAsync();
        var b = await CenterAsync();
        await PlanAsync(year, 3, revenue, a.Id, 300m);
        await PlanAsync(year, 3, revenue, b.Id, 200m);
        var unassigned = await PlanAsync(year, 3, expense, null, 100m);
        var changed = await PlanAsync(year, 3, expense, null, 120m);
        Assert.Equal(unassigned.Id, changed.Id);
        Assert.NotNull(changed.UpdatedAtUtc);
        await PlanAsync(year, 4, expense, a.Id, 200m);
        var receipt = await PostAsync(year, 3, new(cash.Code, 100m, 0m), new(revenue.Code, 0m, 70m, null, a.Id), new(revenue.Code, 0m, 30m, null, b.Id));
        await PostAsync(year, 3, new(expense.Code, 15m, 0m, null, a.Id), new(expense.Code, 5m, 0m), new(cash.Code, 0m, 20m));
        Assert.Equal(a.Id, receipt.Entry.Lines[1].CostCenterId);
        Assert.Equal(a.Name, receipt.Entry.Lines[1].CostCenterName);
        await ReadAsync<CostCenterResponse>(await _ana.PatchAsJsonAsync(Centers + $"/{a.Id}/status", new { isActive = false }, Ct));

        var report = await _ana.GetFromJsonAsync<BudgetExecutionReport>(Budgets + $"?year={year}", Ct);
        Assert.Equal(12, report!.Months.Count);
        Assert.Equal(500m, report.Totals.IncomeBudget);
        Assert.Equal(100m, report.Totals.IncomeActual);
        Assert.Equal(320m, report.Totals.ExpenseBudget);
        Assert.Equal(20m, report.Totals.ExpenseActual);
        Assert.Equal(80m, report.Totals.NetActual);
        Assert.Equal(180m, report.Totals.NetBudget);
        Assert.Equal(-100m, report.Totals.NetVariance);
        var incomeLine = Assert.Single(report.Lines, l => l.AccountId == revenue.Id && l.CostCenterId == a.Id);
        Assert.Equal(-230m, incomeLine.Variance);
        Assert.False(incomeLine.IsFavorable);
        var expenseLine = Assert.Single(report.Lines, l => l.AccountId == expense.Id && l.CostCenterId is null);
        Assert.Equal(-115m, expenseLine.Variance);
        Assert.True(expenseLine.IsFavorable);
        Assert.Equal(0m, report.Months.Single(m => m.Month == 1).Totals.NetActual);
        Assert.Equal(200m, report.Months.Single(m => m.Month == 4).Totals.ExpenseBudget);
        Assert.Equal(0m, report.Months.Single(m => m.Month == 4).Totals.ExpenseActual);
        Assert.Contains(report.Lines, l => l.CostCenterId == a.Id && !l.CenterIsActive);
        Assert.True(report.Reconciliation.IsReconciled);
        Assert.Equal(15m, report.Reconciliation.Assigned.ExpenseActual);
        Assert.Equal(5m, report.Reconciliation.WithoutCenter.ExpenseActual);
        var filtered = await _ana.GetFromJsonAsync<BudgetExecutionReport>(Budgets + $"?year={year}&month=3&costCenterId={a.Id}", Ct);
        Assert.Equal(70m, filtered!.Totals.IncomeActual);
        Assert.Equal(15m, filtered.Totals.ExpenseActual);
        Assert.All(filtered.Lines, l => Assert.Equal(a.Id, l.CostCenterId));
        var without = await _ana.GetFromJsonAsync<BudgetExecutionReport>(Budgets + $"?year={year}&withoutCenter=true", Ct);
        Assert.Equal(5m, without!.Totals.ExpenseActual);
        Assert.All(without.Lines, l => Assert.Null(l.CostCenterId));
        var balance = await _ana.GetFromJsonAsync<TrialBalanceResponse>($"/api/v1/accounting/trial-balance?from={year}-01-01&to={year}-12-31&account={revenue.Code}", Ct);
        Assert.Equal(report.Totals.IncomeActual, Assert.Single(balance!.Items).PeriodCredit);
        var empty = await _bruno.GetFromJsonAsync<BudgetExecutionReport>(Budgets + $"?year={year}", Ct);
        Assert.Empty(empty!.Lines);
        Assert.Equal(0m, empty.Totals.NetActual);
    }

    [Fact]
    public async Task Importes_negativos_conservan_su_signo_y_variacion_en_cuentas_de_contrapartida()
    {
        const int year = 2087;
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, year, Ct);
        var revenue = await AccountAsync("Income", "Debit");
        var expense = await AccountAsync("Expense", "Credit");
        var cash = await AccountAsync("Asset", "Debit");
        var center = await CenterAsync();
        await PlanAsync(year, 6, revenue, center.Id, -10m);
        await PlanAsync(year, 6, expense, null, -6m);
        await PostAsync(year, 6, new(revenue.Code, 12m, 0m, null, center.Id),
            new(expense.Code, 0m, 5m), new(cash.Code, 0m, 7m));

        var report = await _ana.GetFromJsonAsync<BudgetExecutionReport>(Budgets + $"?year={year}&month=6", Ct);
        Assert.NotNull(report);
        var income = Assert.Single(report.Lines, l => l.AccountId == revenue.Id);
        Assert.Equal(-10m, income.Budget);
        Assert.Equal(-12m, income.Actual);
        Assert.Equal(-2m, income.Variance);
        Assert.False(income.IsFavorable);
        var cost = Assert.Single(report.Lines, l => l.AccountId == expense.Id);
        Assert.Equal(-6m, cost.Budget);
        Assert.Equal(-5m, cost.Actual);
        Assert.Equal(1m, cost.Variance);
        Assert.False(cost.IsFavorable);
        Assert.Equal(-4m, report.Totals.NetBudget);
        Assert.Equal(-7m, report.Totals.NetActual);
        Assert.Equal(-3m, report.Totals.NetVariance);
        Assert.True(report.Reconciliation.IsReconciled);
    }

    [Fact]
    public async Task Centro_forma_parte_de_idempotencia_y_reverso_conserva_centro_desactivado()
    {
        const int year = 2098;
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, year, Ct);
        var cash = await AccountAsync("Asset", "Debit");
        var expense = await AccountAsync();
        var center = await CenterAsync();
        var other = await CenterAsync();
        var request = new CreateManualJournalEntryRequest(Guid.CreateVersion7(), new DateOnly(year, 5, 10), "Gasto con centro",
            [new(expense.Code, 40m, 0m, null, center.Id), new(cash.Code, 0m, 40m)]);
        var original = await ReadAsync<ManualJournalEntryResponse>(await _ana.PostAsJsonAsync("/api/v1/accounting/manual-entries", request, Ct), HttpStatusCode.Created);
        await ReadAsync<CostCenterResponse>(await _ana.PatchAsJsonAsync(Centers + $"/{center.Id}/status", new { isActive = false }, Ct));
        var retry = await ReadAsync<ManualJournalEntryResponse>(await _ana.PostAsJsonAsync("/api/v1/accounting/manual-entries", request, Ct));
        Assert.True(retry.AlreadyProcessed);
        Assert.Equal(original.Id, retry.Id);
        using var conflict = await _ana.PostAsJsonAsync("/api/v1/accounting/manual-entries", request with
        {
            Lines = [new(expense.Code, 40m, 0m, null, other.Id), new(cash.Code, 0m, 40m)],
        }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var inactive = await _ana.PostAsJsonAsync("/api/v1/accounting/manual-entries", request with { OperationId = Guid.CreateVersion7() }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inactive.StatusCode);
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var reverse = await scope.ServiceProvider.GetRequiredService<IAccountingPostingService>()
            .ReverseAsync(original.Id, new DateOnly(year, 5, 12), "Corregir", "pres-rev:" + Guid.NewGuid().ToString("N"), Ct);
        var reversed = await _ana.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{reverse.JournalEntryId}", Ct);
        Assert.Equal(center.Id, reversed!.Lines[0].CostCenterId);
        Assert.Equal(40m, reversed.Lines[0].Credit);
        var report = await _ana.GetFromJsonAsync<BudgetExecutionReport>(Budgets + $"?year={year}&accountId={expense.Id}", Ct);
        Assert.Equal(0m, report!.Totals.ExpenseActual);
        Assert.Contains(report.Lines, l => l.CostCenterId == center.Id);
    }

    [Fact]
    public async Task Rechaza_centros_ajenos_cuentas_excluidas_y_edicion_en_mes_cerrado_o_con_ejecucion()
    {
        const int year = 2099;
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, year, Ct);
        var expense = await AccountAsync();
        var revenue = await AccountAsync("Income", "Credit");
        var cash = await AccountAsync("Asset", "Debit");
        var foreign = await CenterAsync(_bruno);
        foreach (var missing in new[] { "year", "month", "accountId", "amount" })
        {
            var incomplete = new Dictionary<string, object> { ["year"] = year, ["month"] = 1, ["accountId"] = expense.Id, ["amount"] = 100m };
            incomplete.Remove(missing);
            using var missingField = await _ana.PutAsJsonAsync(Budgets, incomplete, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, missingField.StatusCode);
        }
        using var badCenter = await _ana.PutAsJsonAsync(Budgets, new SaveBudgetRequest(year, 1, expense.Id, foreign.Id, 100m), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badCenter.StatusCode);
        using var badAccount = await _ana.PutAsJsonAsync(Budgets, new SaveBudgetRequest(year, 1, cash.Id, null, 100m), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badAccount.StatusCode);
        var own = await CenterAsync();
        using var badPosting = await _ana.PostAsJsonAsync("/api/v1/accounting/manual-entries",
            new CreateManualJournalEntryRequest(Guid.CreateVersion7(), new DateOnly(year, 1, 10), "Centro en banco",
                [new(cash.Code, 10m, 0m, null, own.Id), new(revenue.Code, 0m, 10m)]), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badPosting.StatusCode);
        await PlanAsync(year, 1, expense, null, 100m);
        await PostAsync(year, 1, new(cash.Code, 20m, 0m), new(revenue.Code, 0m, 20m));
        using var locked = await _ana.PutAsJsonAsync(Budgets, new SaveBudgetRequest(year, 1, expense.Id, null, 200m), Ct);
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        using var problem = JsonDocument.Parse(await locked.Content.ReadAsStringAsync(Ct));
        Assert.Equal("budget_month_has_execution", problem.RootElement.GetProperty("code").GetString());
        // Buscar por fecha evita depender de la primera página del catálogo compartido.
        using var periodScope = _api.Services.CreateScope();
        periodScope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var period = await periodScope.ServiceProvider.GetRequiredService<IAccountingPeriodService>().FindByDateAsync(new DateOnly(year, 2, 1), Ct);
        Assert.NotNull(period);
        using var close = await _ana.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/close", new { reason = "Cerrar mes sin ejecución" }, Ct);
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        using var closedBudget = await _ana.PutAsJsonAsync(Budgets, new SaveBudgetRequest(year, 2, expense.Id, null, 1m), Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, closedBudget.StatusCode);
        var options = await _ana.GetFromJsonAsync<BudgetOptionsResponse>(Budgets + "/options", Ct);
        Assert.DoesNotContain(options!.Accounts, a => a.Id == cash.Id);
        using var badFilter = await _ana.GetAsync(Budgets + $"?year={year}&costCenterId={own.Id}&withoutCenter=true", Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badFilter.StatusCode);
    }

    [Fact]
    public async Task La_edicion_espera_al_asiento_concurrente_y_rechaza_al_ver_su_ejecucion()
    {
        const int year = 2100;
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, year, Ct);
        var cash = await AccountAsync("Asset", "Debit");
        var expense = await AccountAsync();
        await PlanAsync(year, 8, expense, null, 100m);
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var db = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<IAccountingPostingService>().PostAsync(new PostingRequest(
            "pres-race:" + Guid.NewGuid().ToString("N"), "accounting", "manual", Guid.CreateVersion7(), new DateOnly(year, 8, 10),
            "Asiento en vuelo", [new(expense.Code, 30m, 0m), new(cash.Code, 0m, 30m)]), Ct);
        var blocker = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
        var pending = _ana.PutAsJsonAsync(Budgets, new SaveBudgetRequest(year, 8, expense.Id, null, 200m), Ct);
        try
        {
            await WaitForBlockedAsync(blocker);
            Assert.False(pending.IsCompleted);
        }
        finally { await transaction.CommitAsync(Ct); }
        using var response = await pending.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Una_contabilizacion_espera_al_presupuesto_en_vuelo_y_ambos_quedan_consistentes()
    {
        const int year = 2086;
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, year, Ct);
        var expense = await AccountAsync();
        var cash = await AccountAsync("Asset", "Debit");
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var db = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<BudgetService>().SaveAsync(new SaveBudgetRequest(year, 4, expense.Id, null, 100m), Ct);
        var blocker = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
        var pending = _ana.PostAsJsonAsync("/api/v1/accounting/manual-entries", new CreateManualJournalEntryRequest(
            Guid.CreateVersion7(), new DateOnly(year, 4, 10), "Ejecución después de presupuesto",
            [new(expense.Code, 20m, 0m), new(cash.Code, 0m, 20m)]), Ct);
        try
        {
            await WaitForBlockedAsync(blocker);
            Assert.False(pending.IsCompleted);
        }
        finally { await transaction.CommitAsync(Ct); }
        using var response = await pending.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var report = await _ana.GetFromJsonAsync<BudgetExecutionReport>(Budgets + $"?year={year}&accountId={expense.Id}", Ct);
        Assert.Equal(100m, report!.Totals.ExpenseBudget);
        Assert.Equal(20m, report.Totals.ExpenseActual);
    }

    [Fact]
    public async Task Tablas_nuevas_tienen_RLS_y_FK_compuesta_sin_debilitar_la_inmutabilidad_del_diario()
    {
        var foreign = await CenterAsync(_bruno);
        var account = await AccountAsync();
        await using var connection = new NpgsqlConnection(database.AppConnectionString);
        await connection.OpenAsync(Ct);
        await using (var check = new NpgsqlCommand("""
            SELECT COUNT(*) = 2 AND bool_and(relrowsecurity AND relforcerowsecurity)
            FROM pg_class WHERE oid IN ('accounting.cost_centers'::regclass, 'accounting.budget_lines'::regclass)
            """, connection))
        {
            Assert.Equal(true, await check.ExecuteScalarAsync(Ct));
        }

        await using (var hidden = new NpgsqlCommand("SELECT count(*) FROM accounting.cost_centers", connection))
        {
            Assert.Equal(0L, await hidden.ExecuteScalarAsync(Ct));
        }

        await using (var immutable = new NpgsqlCommand("""
            SELECT NOT has_table_privilege('erp_runtime', 'accounting.journal_entry_lines', 'UPDATE')
               AND NOT has_table_privilege('erp_runtime', 'accounting.journal_entry_lines', 'DELETE')
            """, connection))
        {
            Assert.Equal(true, await immutable.ExecuteScalarAsync(Ct));
        }

        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var context = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection, transaction))
        {
            context.Parameters.AddWithValue("tenant", DevelopmentSeeder.TenantAndinaId.ToString());
            await context.ExecuteNonQueryAsync(Ct);
        }

        await using var insert = new NpgsqlCommand("""
            INSERT INTO accounting.budget_lines
                (id, tenant_id, year, month, account_id, cost_center_id, amount, created_at_utc)
            VALUES (gen_random_uuid(), @tenant, 2085, 1, @account, @center, 100, now())
            """, connection, transaction);
        insert.Parameters.AddWithValue("tenant", DevelopmentSeeder.TenantAndinaId);
        insert.Parameters.AddWithValue("account", account.Id);
        insert.Parameters.AddWithValue("center", foreign.Id);
        var error = await Assert.ThrowsAsync<PostgresException>(async () => await insert.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        await transaction.RollbackAsync(Ct);
    }

    [Fact]
    public async Task Devolucion_parcial_conserva_los_centros_historicos_de_ingresos_y_costos()
    {
        const int year = 2085;
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, year, Ct);
        var cash = await AccountAsync("Asset", "Debit");
        var revenue = await AccountAsync("Income", "Credit");
        var vat = await AccountAsync("Liability", "Credit");
        var cost = await AccountAsync();
        var stock = await AccountAsync("Asset", "Debit");
        var salesCenter = await CenterAsync();
        var costCenter = await CenterAsync();
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var service = scope.ServiceProvider.GetRequiredService<IAccountingPostingService>();
        var original = await service.PostAsync(new PostingRequest("pres-sale:" + Guid.NewGuid().ToString("N"),
            "sales", "sale", Guid.CreateVersion7(), new DateOnly(year, 3, 10), "Venta con centros", [
                new(cash.Code, 115m, 0m, "Caja por venta al contado"),
                new(revenue.Code, 0m, 100m, "Ingresos de venta", salesCenter.Id),
                new(vat.Code, 0m, 15m, "IVA calculado"),
                new(cost.Code, 40m, 0m, "Costo de mercancía vendida", costCenter.Id),
                new(stock.Code, 0m, 40m, "Salida de inventario")]), Ct);
        await ReadAsync<CostCenterResponse>(await _ana.PatchAsJsonAsync(Centers + $"/{salesCenter.Id}/status", new { isActive = false }, Ct));
        await ReadAsync<CostCenterResponse>(await _ana.PatchAsJsonAsync(Centers + $"/{costCenter.Id}/status", new { isActive = false }, Ct));
        var correction = Guid.CreateVersion7();
        var returned = await service.PostSaleReturnAsync(original.JournalEntryId, new DateOnly(year, 3, 12),
            "Devolución", correction, new SaleReturnPostingAmounts(20m, 3m, 8m), Ct);
        var retry = await service.PostSaleReturnAsync(original.JournalEntryId, new DateOnly(year, 3, 12),
            "Devolución", correction, new SaleReturnPostingAmounts(20m, 3m, 8m), Ct);
        Assert.True(retry.AlreadyProcessed);
        Assert.Equal(returned.JournalEntryId, retry.JournalEntryId);
        var detail = await _ana.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{returned.JournalEntryId}", Ct);
        Assert.Equal(salesCenter.Id, Assert.Single(detail!.Lines, l => l.AccountId == revenue.Id).CostCenterId);
        Assert.Equal(costCenter.Id, Assert.Single(detail.Lines, l => l.AccountId == cost.Id).CostCenterId);
        var report = await _ana.GetFromJsonAsync<BudgetExecutionReport>(Budgets + $"?year={year}", Ct);
        Assert.Equal(80m, report!.Totals.IncomeActual);
        Assert.Equal(32m, report.Totals.ExpenseActual);
        Assert.Equal(0m, report.Reconciliation.WithoutCenter.IncomeActual);
        Assert.Equal(0m, report.Reconciliation.WithoutCenter.ExpenseActual);
        await Assert.ThrowsAsync<DomainException>(() => service.PostAsync(new PostingRequest(
            "pres-inv:" + Guid.NewGuid().ToString("N"), "inventory", "test", Guid.CreateVersion7(), new DateOnly(year, 3, 12),
            "Centro en inventario", [new(cost.Code, 1m, 0m, null, costCenter.Id), new(stock.Code, 0m, 1m)]), Ct));
    }

    [Fact]
    public async Task Escritura_rechaza_instantanea_antigua_para_no_omitir_ejecucion_concurrente()
    {
        using var scope = _api.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var db = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, Ct);
        var error = await Assert.ThrowsAsync<DomainException>(() => scope.ServiceProvider.GetRequiredService<BudgetService>()
            .SaveAsync(new SaveBudgetRequest(2026, 1, Guid.NewGuid(), null, 100m), Ct));
        Assert.Equal("budget_transaction_isolation_invalid", error.Code);
        await transaction.RollbackAsync(Ct);
    }

    private async Task WaitForBlockedAsync(int blocker)
    {
        await using var connection = new NpgsqlConnection(database.MigratorConnectionString);
        await connection.OpenAsync(Ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            await using var query = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM pg_locks WHERE NOT granted AND @blocker = ANY(pg_blocking_pids(pid)))", connection);
            query.Parameters.AddWithValue("blocker", blocker);
            if ((bool)(await query.ExecuteScalarAsync(deadline.Token))!) { return; }
            await Task.Delay(25, deadline.Token);
        }
    }
}
