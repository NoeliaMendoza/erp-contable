using System.Net;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class BudgetFrontendTests
{
    private static readonly Guid CenterId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ExpenseId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid RevenueId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web) { IgnoreReadOnlyProperties = true };
    private static CostCenterItem Center(bool active = true) => new(CenterId, "ADM", "Administración", active,
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), null, null, null);

    [Fact]
    public async Task Centros_crean_editan_y_confirman_baja_sin_perder_el_historico()
    {
        var writes = new List<(HttpMethod Method, string Path, string Body)>();
        CostCenterItem? saved = null;
        var client = Client(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                var include = request.RequestUri!.Query.Contains("isActive=true", StringComparison.Ordinal);
                var rows = saved is null || (include && !saved.IsActive) ? Array.Empty<CostCenterItem>() : new[] { saved! };
                return Json(new PagedResult<CostCenterItem>(rows, rows.Length, 1, 20));
            }

            var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            writes.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            if (request.Method == HttpMethod.Patch)
            {
                saved = saved! with { IsActive = false };
            }
            else
            {
                var payload = JsonSerializer.Deserialize<SaveCenterPayload>(body, WebJson)!;
                saved = Center() with { Code = payload.Code, Name = payload.Name };
            }

            return Json(saved);
        });
        var vm = new CostCentersViewModel(new BudgetApi(client), Session("accounting.cost-centers.write"));
        await vm.LoadCommand.ExecutionTask!;
        Assert.True(vm.IsEmpty);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(vm.FormError);
        Assert.Empty(writes);

        vm.Code = " ADM "; vm.Name = " Administración ";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(HttpMethod.Post, Assert.Single(writes).Method);
        Assert.Contains("\"code\":\"ADM\"", writes[0].Body);
        Assert.Equal("ADM - Administración", Assert.Single(vm.Centers).Display);
        Assert.NotNull(vm.SuccessMessage);
        vm.EditCommand.Execute(vm.Centers[0]);
        vm.Name = "Oficina central";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(HttpMethod.Put, writes[1].Method);
        Assert.EndsWith($"/{CenterId:D}", writes[1].Path);
        vm.RequestToggleCommand.Execute(vm.Centers[0]);
        Assert.NotNull(vm.PendingToggle);
        Assert.Equal(2, writes.Count);
        vm.CancelToggleCommand.Execute(null);
        Assert.Null(vm.PendingToggle);
        vm.RequestToggleCommand.Execute(vm.Centers[0]);
        await vm.ConfirmToggleCommand.ExecuteAsync(null);
        Assert.Equal(HttpMethod.Patch, writes[2].Method);
        Assert.Contains("false", writes[2].Body);
        Assert.Null(vm.PendingToggle);
        Assert.Empty(vm.Centers);
        vm.IncludeInactive = true;
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.Equal("Inactivo", Assert.Single(vm.Centers).StatusLabel);
        Assert.Contains("Inactivo", vm.Centers[0].Display);
        vm.NewCenterCommand.Execute(null);
        Assert.Null(vm.Editing);
        Assert.Empty(vm.Code);
    }

    [Fact]
    public async Task Centros_paginan_buscan_y_se_recuperan_de_un_error_sin_permitir_escritura_a_consulta()
    {
        var urls = new List<string>();
        var fail = true;
        var client = Client(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            urls.Add(request.RequestUri!.PathAndQuery);
            return fail ? Json(new { detail = "Error temporal" }, HttpStatusCode.ServiceUnavailable)
                : Json(new PagedResult<CostCenterItem>([Center()], 21, request.RequestUri.Query.Contains("page=2&", StringComparison.Ordinal) ? 2 : 1, 20));
        });
        var vm = new CostCentersViewModel(new BudgetApi(client), Session());
        await vm.LoadCommand.ExecutionTask!;
        Assert.NotNull(vm.ErrorMessage);
        fail = false;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.CanGoNext);
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Page);
        Assert.True(vm.CanGoPrevious);
        await vm.PreviousCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Page);
        vm.Search = "ADM & oficina";
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.Contains("search=ADM%20%26%20oficina", urls[^1]);
        var before = urls.Count;
        vm.Code = "X"; vm.Name = "Sin permiso";
        await vm.SaveCommand.ExecuteAsync(null);
        vm.EditCommand.Execute(Center());
        vm.RequestToggleCommand.Execute(Center());
        await vm.ConfirmToggleCommand.ExecuteAsync(null);
        Assert.Equal(before, urls.Count);
        Assert.Null(vm.Editing);
        Assert.Null(vm.PendingToggle);
        Assert.Contains("Página 1 de 2", vm.PageLabel);
    }

    [Fact]
    public async Task Presupuesto_carga_opciones_cuadre_y_meses_vacios_y_envia_importe_decimal_inequivoco()
    {
        var urls = new List<string>();
        SaveBudgetPayload? payload = null;
        var client = Client(request =>
        {
            urls.Add(request.RequestUri!.PathAndQuery);
            if (request.Method == HttpMethod.Put)
            {
                payload = JsonSerializer.Deserialize<SaveBudgetPayload>(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult(), WebJson)!;
                return Json(new SavedBudgetItem(Guid.NewGuid(), payload.Year, payload.Month, payload.AccountId, payload.CostCenterId, payload.Amount));
            }

            return request.RequestUri.AbsolutePath.EndsWith("/options", StringComparison.Ordinal) ? Json(Options()) : Json(Report());
        });
        var vm = new BudgetsViewModel(new BudgetApi(client), Session("accounting.budgets.write"), new EcuadorBoundaryClock());
        await vm.InitializeCommand.ExecutionTask!;
        Assert.Equal(2026, vm.Year);
        Assert.Equal(11, vm.FormMonth!.Value);
        Assert.Equal(2, vm.Accounts.Count);
        Assert.Null(vm.Centers[0].Id);
        Assert.True(vm.HasReport);
        Assert.False(vm.IsEmpty);
        Assert.Equal(12, vm.MonthlyTotals.Count);
        Assert.Contains("Cuadre correcto", vm.ReconciliationLabel);
        Assert.Contains("Sin centro", vm.ReconciliationLabel);
        Assert.Equal(45m, vm.Report!.Totals.NetActual);
        Assert.Equal(50m, vm.Report.Totals.NetBudget);
        Assert.Contains("Resultado", vm.Report.Totals.NetLabel);
        Assert.Contains("Ingresos", vm.Report.Totals.IncomeLabel);
        Assert.Contains("Costos/gastos", vm.Report.Totals.ExpenseLabel);
        Assert.Equal("Desfavorable", vm.Lines[0].FavorableLabel);
        Assert.Contains("Gastos", vm.Lines[0].AccountLabel);
        Assert.Equal("Administración", vm.Lines[0].CenterLabel);
        Assert.False(string.IsNullOrWhiteSpace(vm.Lines[0].MonthLabel));
        Assert.False(string.IsNullOrWhiteSpace(vm.Lines[0].BudgetLabel));
        Assert.False(string.IsNullOrWhiteSpace(vm.Lines[0].ActualLabel));
        Assert.False(string.IsNullOrWhiteSpace(vm.Lines[0].VarianceLabel));
        Assert.Contains("Resultado", vm.MonthlyTotals[0].Label);

        vm.FormAccount = vm.Accounts[0];
        vm.FormCenter = vm.Centers[1];
        foreach (var invalidAmount in new[] { "1,250.50", "-", " ", "+125", "1 000" })
        {
            vm.AmountText = invalidAmount;
            await vm.SaveCommand.ExecuteAsync(null);
            Assert.NotNull(vm.FormError);
            Assert.Null(payload);
        }
        vm.AmountText = "-125,50";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(payload);
        Assert.Equal(-125.50m, payload.Amount);
        Assert.Equal(CenterId, payload.CostCenterId);
        Assert.Equal(ExpenseId, payload.AccountId);
        Assert.Null(vm.FormError);
        Assert.NotNull(vm.SuccessMessage);

        vm.FilterMonth = vm.Months[2];
        vm.FilterAccount = vm.Accounts[0];
        vm.FilterCenter = vm.CenterFilters.Single(c => c.WithoutCenter);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Contains("month=3", urls[^1]);
        Assert.Contains($"accountId={ExpenseId:D}", urls[^1]);
        Assert.Contains("withoutCenter=true", urls[^1]);
        await vm.ClearFiltersCommand.ExecuteAsync(null);
        Assert.Null(vm.FilterAccount);
        Assert.Equal(0, vm.FilterMonth!.Value);
        Assert.DoesNotContain("&accountId=", urls[^1]);
    }

    [Fact]
    public async Task Presupuesto_conserva_datos_ante_error_y_no_escribe_sin_permiso()
    {
        var fail = false;
        var requests = 0;
        var client = Client(request =>
        {
            requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            if (fail) { return Json(new { detail = "Error temporal" }, HttpStatusCode.ServiceUnavailable); }
            return request.RequestUri!.AbsolutePath.EndsWith("/options", StringComparison.Ordinal) ? Json(Options()) : Json(Report());
        });
        var vm = new BudgetsViewModel(new BudgetApi(client), Session(), new EcuadorBoundaryClock());
        await vm.InitializeCommand.ExecutionTask!;
        var previous = vm.Report;
        fail = true;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Same(previous, vm.Report);
        Assert.NotNull(vm.ErrorMessage);
        var before = requests;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(before, requests);
        vm.YearText = "año inválido";
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.NotNull(vm.FormError);
        Assert.Equal(before, requests);
        vm.Year = 1899;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.NotNull(vm.FormError);
        Assert.Equal(before, requests);
        vm.Year = 2026; fail = false;
        await vm.InitializeCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.HasReport);
    }

    [Fact]
    public async Task Editar_presupuesto_restaura_sus_dimensiones_y_rechaza_un_centro_inactivo()
    {
        var writes = 0;
        var client = Client(request =>
        {
            if (request.Method != HttpMethod.Get) { writes++; }
            return request.RequestUri!.AbsolutePath.EndsWith("/options", StringComparison.Ordinal) ? Json(Options()) : Json(Report());
        });
        var vm = new BudgetsViewModel(new BudgetApi(client), Session("accounting.budgets.write"), new EcuadorBoundaryClock());
        await vm.InitializeCommand.ExecutionTask!;
        vm.YearText = "2027";
        vm.EditCommand.Execute(vm.Lines[0]);
        Assert.Equal("2026", vm.YearText);
        Assert.Equal(ExpenseId, vm.FormAccount!.Id);
        Assert.Equal(CenterId, vm.FormCenter!.Id);
        Assert.Equal(3, vm.FormMonth!.Value);
        Assert.Null(vm.FormError);
        vm.EditCommand.Execute(vm.Lines[0] with { CostCenterId = Guid.NewGuid(), CenterIsActive = false });
        Assert.Null(vm.FormCenter);
        Assert.Contains("inactivo", vm.FormError!);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task Asiento_manual_envia_centro_opcional_y_lo_retira_al_elegir_una_cuenta_excluida()
    {
        var cashId = Guid.NewGuid();
        CreateManualJournalEntryPayload? posted = null;
        var client = Client(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/v1/accounts")
            {
                return Json(new PagedResult<AccountItem>([
                    new(ExpenseId, "5.1", "Gastos", "Expense", "Debit", null, true, true),
                    new(cashId, "1.1", "Caja", "Asset", "Debit", null, true, true)], 2, 1, 100));
            }
            if (path == "/api/v1/accounting/cost-centers") { return Json(new PagedResult<CostCenterItem>([Center()], 1, 1, 100)); }
            posted = JsonSerializer.Deserialize<CreateManualJournalEntryPayload>(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult(), WebJson)!;
            return Json(new ManualJournalEntryResult(Guid.NewGuid(), posted.OperationId, false,
                new JournalEntryItem(Guid.NewGuid(), posted.AccountingDate, posted.Description, "Posted", "accounting", "manual",
                    posted.OperationId, DateTimeOffset.UtcNow, 10m, 10m, [])));
        });
        var vm = new ManualJournalViewModel(new ManualJournalApi(client), new AccountingApi(client),
            Session("accounting.entries.post", "accounting.accounts.read", "accounting.cost-centers.read"), costCentersApi: new BudgetApi(client));
        await vm.LoadAccountsCommand.ExecutionTask!;
        Assert.True(vm.CanReadCenters);
        Assert.Equal(2, vm.CostCenters.Count);
        vm.Description = "Gasto administrativo";
        vm.Lines[0].SelectedAccount = vm.SelectableAccounts.Single(a => a.Id == ExpenseId);
        vm.Lines[0].DebitText = "10";
        vm.Lines[0].SelectedCenter = vm.CostCenters[1];
        vm.Lines[1].SelectedAccount = vm.SelectableAccounts.Single(a => a.Id == cashId);
        vm.Lines[1].CreditText = "10";
        await vm.PostCommand.ExecuteAsync(null);
        Assert.NotNull(posted);
        Assert.Equal(CenterId, posted.Lines[0].CostCenterId);
        Assert.Null(posted.Lines[1].CostCenterId);
        Assert.True(vm.Lines[0].CanAssignCenter);
        vm.Lines[0].SelectedAccount = vm.Lines[1].SelectedAccount;
        Assert.False(vm.Lines[0].CanAssignCenter);
        Assert.Null(vm.Lines[0].SelectedCenter);
    }

    [Fact]
    public async Task Filtro_de_centro_historico_no_cambia_a_todos_cuando_el_nuevo_ano_no_tiene_datos()
    {
        var historicalId = Guid.NewGuid();
        var initial = Report();
        var response = initial with
        {
            Lines = [initial.Lines[0] with { CostCenterId = historicalId, CostCenterName = "Centro histórico", CenterIsActive = false }],
        };
        var client = Client(request => request.RequestUri!.AbsolutePath.EndsWith("/options", StringComparison.Ordinal)
            ? Json(Options()) : Json(response));
        var vm = new BudgetsViewModel(new BudgetApi(client), Session("accounting.budgets.read"), new EcuadorBoundaryClock());
        await vm.InitializeCommand.ExecutionTask!;
        vm.FilterCenter = vm.CenterFilters.Single(c => c.Id == historicalId);
        response = initial with { Year = 2027, Lines = [] };
        vm.YearText = "2027";
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Empty(vm.Lines);
        Assert.Equal(historicalId, vm.FilterCenter!.Id);
        Assert.Contains("histórico", vm.FilterCenter.Display);
        Assert.Equal(2027, vm.Report!.Year);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Guardados_fallidos_o_cancelados_conservan_el_borrador_sin_anunciar_exito_ni_recargar(bool cancel)
    {
        HttpResponseMessage Failure()
        {
            if (cancel) { throw new OperationCanceledException(); }
            return Json(new { detail = "No se pudo guardar" }, HttpStatusCode.Conflict);
        }

        var centerReads = 0;
        var centersClient = Client(request =>
        {
            if (request.Method != HttpMethod.Get) { return Failure(); }
            centerReads++;
            return Json(new PagedResult<CostCenterItem>([Center()], 1, 1, 20));
        });
        var centers = new CostCentersViewModel(new BudgetApi(centersClient), Session("accounting.cost-centers.write"));
        await centers.LoadCommand.ExecutionTask!;
        centers.Code = "NUEVO"; centers.Name = "Borrador";
        await centers.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Borrador", centers.Name);
        Assert.Null(centers.SuccessMessage);
        Assert.Equal(1, centerReads);
        centers.RequestToggleCommand.Execute(centers.Centers[0]);
        await centers.ConfirmToggleCommand.ExecuteAsync(null);
        Assert.NotNull(centers.PendingToggle);
        Assert.Equal(1, centerReads);
        Assert.False(centers.IsBusy);

        var budgetReads = 0;
        var failOptions = false;
        var options = Options();
        var budgetClient = Client(request =>
        {
            if (request.Method != HttpMethod.Get) { return Failure(); }
            budgetReads++;
            if (failOptions) { return Failure(); }
            return request.RequestUri!.AbsolutePath.EndsWith("/options", StringComparison.Ordinal) ? Json(options) : Json(Report());
        });
        var budget = new BudgetsViewModel(new BudgetApi(budgetClient), Session("accounting.budgets.write"), new EcuadorBoundaryClock());
        await budget.InitializeCommand.ExecutionTask!;
        var previous = budget.Report;
        budget.FormAccount = budget.Accounts[0]; budget.FormCenter = budget.Centers[1]; budget.AmountText = "10";
        await budget.SaveCommand.ExecuteAsync(null);
        Assert.Same(previous, budget.Report);
        Assert.Equal("10", budget.AmountText);
        Assert.Null(budget.SuccessMessage);
        Assert.Equal(2, budgetReads);
        Assert.False(budget.IsBusy);
        Assert.Equal(cancel, budget.ErrorMessage is null);
        failOptions = true;
        await budget.InitializeCommand.ExecuteAsync(null);
        Assert.Equal(3, budgetReads);
        Assert.Same(previous, budget.Report);
        failOptions = false;
        await budget.InitializeCommand.ExecuteAsync(null);
        Assert.Equal(CenterId, budget.FormCenter!.Id);
        Assert.Equal(ExpenseId, budget.FormAccount!.Id);
        options = options with { Centers = [] };
        await budget.InitializeCommand.ExecuteAsync(null);
        Assert.Null(budget.FormCenter);
        var beforeInvalidSave = budgetReads;
        await budget.SaveCommand.ExecuteAsync(null);
        Assert.Equal(beforeInvalidSave, budgetReads);
        Assert.NotNull(budget.FormError);
        await budget.InitializeCommand.ExecuteAsync(null);
        Assert.Null(budget.FormCenter);
    }

    private static BudgetOptionsItem Options() => new([
        new(ExpenseId, "5.1", "Gastos", "Expense", "Debit"), new(RevenueId, "4.1", "Ventas", "Income", "Credit")], [Center()]);

    private static BudgetReportItem Report()
    {
        var totals = new BudgetTotalsItem(100m, 120m, 50m, 75m);
        return new BudgetReportItem(2026, null, null, null, false, [
            new(ExpenseId, "5.1", "Gastos", "Expense", 3, CenterId, "ADM", "Administración", true, Guid.NewGuid(), 50m, 75m, 25m, false),
            new(RevenueId, "4.1", "Ventas", "Income", 3, null, null, "Sin centro", true, null, 100m, 120m, 20m, true)],
            totals, Enumerable.Range(1, 12).Select(m => new BudgetMonthItem(m, m == 3 ? totals : new BudgetTotalsItem(0m, 0m, 0m, 0m))).ToList(),
            new BudgetReconciliationItem(totals, new BudgetTotalsItem(0m, 0m, 50m, 75m), new BudgetTotalsItem(100m, 120m, 0m, 0m), true));
    }

    private static SessionState Session(params string[] permissions)
    {
        var session = new SessionState();
        session.SignIn("joel@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Empresa de prueba");
        session.SetTenantDetails(permissions, ["accounting"]);
        return session;
    }

    private static HttpResponseMessage Json<T>(T payload, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(payload, WebJson), Encoding.UTF8, "application/json") };
    private static ErpApiClient Client(Func<HttpRequestMessage, HttpResponseMessage> handle) =>
        new(new HttpClient(new Handler(handle)) { BaseAddress = new Uri("https://api.test/") });
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(handle(request));
    }
    private sealed class EcuadorBoundaryClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 1, 1, 0, 0, TimeSpan.Zero);
    }
}
