using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Web;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Accounting.Views;
using ERP.Frontend.Modules.Reporting;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>Libro mayor, balance de comprobación y balance general en formato de libro, con su hoja de Excel.</summary>
public sealed class AccountingBooksFrontendTests
{
    private const string Company = "Comercial Andina Demo S.A.";
    private static readonly Guid CashId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly TimeProvider Clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero));

    private static HttpResponseMessage Json<T>(T value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value, Web), Encoding.UTF8, "application/json") };

    private static ErpApiClient Api(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        new(new HttpClient(new OperationsDashboardFrontendTests.StubHandler(responder)) { BaseAddress = new Uri("https://api.test/") });

    private static string SheetText(ReportingExportFile file)
    {
        using var zip = new ZipArchive(new MemoryStream(file.Content), ZipArchiveMode.Read);
        var text = new StringBuilder();
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(entry.Open());
            text.Append(reader.ReadToEnd());
        }

        return text.ToString();
    }

    // Libro mayor

    private static GeneralLedgerMovementItem Movement(int day, decimal debit, decimal credit, decimal balance, string? memo = null) =>
        new(Guid.NewGuid(), new DateOnly(2026, 12, day), new DateTimeOffset(2026, 12, day, 15, 0, 0, TimeSpan.Zero),
            $"Venta de mercaderías según factura {day:000}", "Posted", "sales", "sale", Guid.NewGuid(), 1, debit, credit, memo, balance);

    private static Func<HttpRequestMessage, HttpResponseMessage> LedgerServer(int movements, List<string> ledgerQueries)
    {
        var all = Enumerable.Range(1, movements)
            .Select(i => Movement(1 + (i % 28), i % 3 == 0 ? 0m : 10m * i, i % 3 == 0 ? 5m : 0m, 500m + i, i == 2 ? "Cobro en efectivo" : null))
            .ToList();
        return request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            if (path == "/api/v1/accounts")
            {
                return Json(new PagedResult<AccountItem>(
                    [new AccountItem(CashId, "1.1.1", "Caja", "Asset", "Debit", null, true, true)], 1, 1, 100));
            }

            if (path == "/api/v1/accounting/ledger")
            {
                ledgerQueries.Add(request.RequestUri.Query);
                var page = int.Parse(query["page"]!, System.Globalization.CultureInfo.InvariantCulture);
                var size = int.Parse(query["pageSize"]!, System.Globalization.CultureInfo.InvariantCulture);
                var items = all.Skip((page - 1) * size).Take(size).ToList();
                return Json(new GeneralLedgerItem(
                    CashId, "1.1.1", "Caja", "Asset", "Debit", true, true,
                    new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31),
                    5500m, 0m, 5500m, 22324.75m, 8630.20m, 27824.75m, 8630.20m, 19194.55m,
                    new PagedResult<GeneralLedgerMovementItem>(items, all.Count, page, size)));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
    }

    private static GeneralLedgerViewModel Ledger(ErpApiClient api)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(OperationsDashboardFrontendTests.TenantId, Company);
        session.SetTenantDetails(["accounting.accounts.read", "accounting.entries.read"], ["accounting"]);
        return new GeneralLedgerViewModel(new GeneralLedgerApi(api), new JournalApi(api), new AccountingApi(api), session, time: Clock);
    }

    [Fact]
    public async Task Libro_mayor_abre_con_saldo_anterior_cierra_con_la_suma_y_descarga_todos_los_movimientos()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var queries = new List<string>();
            var ledger = Ledger(Api(LedgerServer(45, queries)));
            var window = HeadlessUi.Show(new GeneralLedgerView { DataContext = ledger }, 1366, 1400);
            await HeadlessUi.WaitUntilAsync(() => ledger.Movements.Count > 0 && !ledger.IsBusy);
            HeadlessUi.Render(window);
            Assert.Equal(Company, ledger.CompanyName);
            Assert.True(ledger.HasCompanyName);
            Assert.Equal("Del 01/12/2026 al 31/12/2026", ledger.RangeLabel);
            Assert.True(ledger.ShowOpeningRow);
            Assert.Equal("01/12/2026", ledger.Report!.OpeningDateLabel);
            Assert.Equal("Caja", ledger.Report.AccountTitle);
            Assert.Equal("Página 1 de 3, 45 movimientos", ledger.PageLabel);
            Assert.Equal("Venta de mercaderías según factura 003, Cobro en efectivo", ledger.Movements[1].DetailText);
            Assert.Equal(ledger.Movements[0].Description, ledger.Movements[0].DetailText);

            await ledger.NextPageCommand.ExecuteAsync(null);
            Assert.False(ledger.ShowOpeningRow);
            HeadlessUi.Render(window);

            queries.Clear();
            var file = await ledger.CreateExcelExportAsync();
            Assert.NotNull(file);
            Assert.Equal("libro-mayor-1-1-1-20261201-20261231.xlsx", file.FileName);
            Assert.All(queries, query => Assert.Contains("pageSize=100", query, StringComparison.Ordinal));
            var sheet = SheetText(file);
            Assert.Contains("LIBRO MAYOR", sheet, StringComparison.Ordinal);
            Assert.Contains("COMERCIAL ANDINA DEMO S.A.", sheet, StringComparison.Ordinal);
            Assert.Contains("Saldo anterior", sheet, StringComparison.Ordinal);
            Assert.Contains("SUMA", sheet, StringComparison.Ordinal);
            Assert.Contains("factura 028", sheet, StringComparison.Ordinal);
            window.Close();
        });
    }

    [Fact]
    public async Task Libro_mayor_sin_cuenta_consultada_no_descarga()
    {
        var ledger = Ledger(Api(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        for (var i = 0; i < 100 && (ledger.IsBusy || ledger.ErrorMessage is null); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Null(await ledger.CreateExcelExportAsync());
        Assert.False(ledger.ShowOpeningRow);
        Assert.Equal(string.Empty, ledger.RangeLabel);
    }

    // Balance de comprobación

    private static TrialBalanceLineItem TrialLine(int index, decimal debit, decimal credit)
    {
        var debtor = Math.Max(debit - credit, 0m);
        var creditor = Math.Max(credit - debit, 0m);
        return new TrialBalanceLineItem(Guid.NewGuid(), $"1.1.{index}", $"Cuenta {index}", "Asset", "Debit", true, true,
            0m, 0m, 0m, 0m, debit, credit, debit, credit, debtor, creditor, debtor - creditor);
    }

    private static TrialBalanceItem TrialReport(int accounts, bool balanced)
    {
        var lines = Enumerable.Range(1, accounts)
            .Select(i => i % 2 == 0 ? TrialLine(i, 0m, 100m) : TrialLine(i, 100m, 0m))
            .ToList();
        var debit = lines.Sum(l => l.ClosingDebit);
        var credit = lines.Sum(l => l.ClosingCredit);
        var totals = new TrialBalanceTotalsItem(0m, 0m, 0m, 0m, debit, credit, debit, credit,
            lines.Sum(l => l.ClosingDebtorBalance), lines.Sum(l => l.ClosingCreditorBalance));
        return new TrialBalanceItem(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), null, false, lines, totals,
            new TrialBalanceReconciliationItem(0, 12, 12, totals, balanced));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Balance_de_comprobacion_muestra_sumas_y_saldos_paginados_con_sumas_de_todas_las_cuentas(bool balanced)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var report = TrialReport(30, balanced);
            var trial = new TrialBalanceViewModel(new TrialBalanceApi(Api(_ => Json(report))), Clock, (_, _, _) => { }, Company);
            var window = HeadlessUi.Show(new TrialBalanceView { DataContext = trial }, 1366, 1400);
            await HeadlessUi.WaitUntilAsync(() => trial.HasLines && !trial.IsBusy);
            HeadlessUi.Render(window);
            Assert.Equal(balanced, trial.IsBalanced);
            Assert.Equal("Del 01/12/2026 al 31/12/2026", trial.RangeSummaryLabel);
            Assert.Equal("30 cuentas", trial.AccountCountLabel);
            Assert.Equal(25, trial.Pager.Items.Count);
            Assert.Equal(2, trial.Pager.TotalPages);
            Assert.Equal("1.500,00", trial.Totals!.SumDebitLabel);
            Assert.Equal("1.500,00", trial.Totals.SumCreditLabel);
            Assert.Equal(string.Empty, trial.Lines[0].SumCreditLabel);
            Assert.Equal("100,00", trial.Lines[0].DebtorLabel);
            Assert.Equal(string.Empty, trial.Lines[1].DebtorLabel);
            Assert.Equal("100,00", trial.Lines[1].CreditorLabel);
            Assert.Equal("100,00", trial.Lines[1].SumCreditLabel);
            Assert.Equal(string.Empty, trial.Lines[1].SumDebitLabel);

            trial.Pager.NextCommand.Execute(null);
            Assert.Equal(5, trial.Pager.Items.Count);
            HeadlessUi.Render(window);

            var sheet = SheetText(trial.CreateExcelExport()!);
            Assert.Contains("BALANCE DE COMPROBACIÓN DE SUMAS Y SALDOS", sheet, StringComparison.Ordinal);
            Assert.Contains("Cuenta 30", sheet, StringComparison.Ordinal);
            Assert.Contains("SUMAS", sheet, StringComparison.Ordinal);
            window.Close();
        });
    }

    [Fact]
    public void Balance_de_comprobacion_sin_consulta_no_descarga()
    {
        var trial = new TrialBalanceViewModel(
            new TrialBalanceApi(Api(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError))), Clock);

        Assert.Null(trial.CreateExcelExport());
        Assert.False(trial.HasCompanyName);
        Assert.False(trial.IsBalanced);
    }

    // Balance general

    private static FinancialStatementLineItem Line(string code, string name, string kind, decimal amount, bool active = true, bool contra = false) =>
        new(IdOf(code), code, name, kind, kind == "Asset" ? "Debit" : "Credit", active, 0m, 0m, amount, contra);

    private static Guid IdOf(string code) =>
        new(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(code))[..16]);

    private static AccountItem Account(string code, string name, string? parent) =>
        new(IdOf(code), code, name, "Asset", "Debit", parent is null ? null : IdOf(parent), true, true);

    /// <summary>Plan jerárquico: Caja cuelga de Efectivo, que cuelga de Activo corriente.</summary>
    private static readonly AccountItem[] Chart =
    [
        Account("1", "Activo", null),
        Account("1.1", "Activo corriente", "1"),
        Account("1.1.1", "Efectivo y equivalentes", "1.1"),
        Account("1.1.1.01", "Caja", "1.1.1"),
        Account("1.1.3", "Bancos", "1.1"),
        Account("1.2", "Activo no corriente", "1"),
        Account("1.2.2", "Depreciación acumulada", "1.2"),
        Account("1.2.9", "Equipo dado de baja", "1.2"),
        Account("2", "Pasivo", null),
        Account("2.1", "Pasivo corriente", "2"),
        Account("2.1.8", "Cuentas por pagar", "2.1"),
        Account("3", "Patrimonio", null),
        Account("3.1", "Capital", "3"),
        Account("3.1.1", "Capital social", "3.1"),
    ];

    private static BalanceSheetItem Statement(decimal priorResult, decimal currentResult, bool balanced = true)
    {
        IReadOnlyList<FinancialStatementLineItem> assets =
        [
            Line("1.1.1.01", "Caja", "Asset", 13694.55m),
            Line("1.9", "Cuenta sin grupo", "Asset", 10m),
            Line("1.1.3", "Bancos", "Asset", 80799.70m),
            Line("1.2.2", "Depreciación acumulada", "Asset", -384m, contra: true),
            Line("1.2.9", "Equipo dado de baja", "Asset", 0m, active: false),
        ];
        IReadOnlyList<FinancialStatementLineItem> liabilities = [Line("2.1.8", "Cuentas por pagar", "Liability", 150m)];
        IReadOnlyList<FinancialStatementLineItem> equity = [Line("3.1.1", "Capital social", "Equity", 90000m)];
        var totalAssets = assets.Sum(a => a.Amount);
        var totalEquity = 90000m + priorResult + currentResult;
        return new BalanceSheetItem(new DateOnly(2026, 12, 31), assets, liabilities, equity, totalAssets, 150m, 90000m,
            priorResult, currentResult, totalEquity, 150m + totalEquity, totalAssets - (150m + totalEquity), balanced);
    }

    [Theory]
    [InlineData(0, 3960.25, false, "Utilidad del ejercicio")]
    [InlineData(1200, -1000, true, "Pérdida del ejercicio")]
    public async Task Balance_general_presenta_secciones_resultado_del_ejercicio_y_firmas(
        double prior, double current, bool hasPrior, string resultTitle)
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var statement = Statement((decimal)prior, (decimal)current, balanced: hasPrior is false);
            var balance = new BalanceSheetViewModel(
                new FinancialStatementsApi(Api(_ => Json(statement))), (_, _, _) => { }, (_, _) => { }, Clock, Company);
            var window = HeadlessUi.Show(new BalanceSheetView { DataContext = balance }, 1366, 1600);
            await HeadlessUi.WaitUntilAsync(() => balance.HasReport && !balance.IsBusy);
            HeadlessUi.Render(window);
            Assert.Equal("Al 31 de diciembre de 2026", balance.CutOffLabel);
            Assert.Equal(hasPrior, balance.HasPriorResults);
            Assert.Equal(resultTitle, balance.CurrentResultTitle);
            Assert.Equal(!hasPrior, balance.IsBalanced);
            Assert.Equal("Resultados acumulados de ejercicios anteriores", balance.PriorResultsTitle);
            Assert.Equal("Equipo dado de baja (inactiva)", balance.AssetLines[4].NameLabel);
            Assert.Equal("Caja", balance.AssetLines[0].NameLabel);

            var file = balance.CreateExcelExport()!;
            Assert.Equal("balance-general-20261231.xlsx", file.FileName);
            var sheet = SheetText(file);
            Assert.Contains("BALANCE GENERAL", sheet, StringComparison.Ordinal);
            Assert.Contains("TOTAL PASIVO Y PATRIMONIO", sheet, StringComparison.Ordinal);
            Assert.Contains("GERENTE", sheet, StringComparison.Ordinal);
            Assert.Contains(resultTitle, sheet, StringComparison.Ordinal);
            Assert.Equal(hasPrior, sheet.Contains("Resultados acumulados", StringComparison.Ordinal));
            window.Close();
        });
    }

    [Fact]
    public void Balance_general_sin_consulta_no_descarga_y_reporta_utilidad_por_defecto()
    {
        var balance = new BalanceSheetViewModel(
            new FinancialStatementsApi(Api(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError))), time: Clock);

        Assert.Null(balance.CreateExcelExport());
        Assert.False(balance.HasCompanyName);
        Assert.False(balance.HasPriorResults);
        Assert.Equal("Utilidad del ejercicio", balance.CurrentResultTitle);
        Assert.Equal("Al 1 de enero de 2026", AccountingBookExports.CutOffText(new DateOnly(2026, 1, 1)));
    }

    [Fact]
    public async Task Balance_general_agrupa_por_el_plan_de_cuentas_con_subtotales()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var statement = Statement(500m, 3960.25m);
            var chartPages = 0;
            var api = Api(request =>
            {
                if (request.RequestUri!.AbsolutePath == "/api/v1/accounts")
                {
                    chartPages++;
                    var page = HttpUtility.ParseQueryString(request.RequestUri.Query)["page"] == "1" ? 1 : 2;
                    var items = page == 1 ? Chart.Take(7).ToArray() : Chart.Skip(7).ToArray();
                    return Json(new PagedResult<AccountItem>(items, Chart.Length, page, 7));
                }

                return Json(statement);
            });
            var opened = new List<Guid>();
            var balance = new BalanceSheetViewModel(new FinancialStatementsApi(api), (id, _, _) => opened.Add(id), time: Clock,
                companyName: Company, chartApi: new AccountingApi(api));
            var window = HeadlessUi.Show(new BalanceSheetView { DataContext = balance }, 1366, 1600);
            await HeadlessUi.WaitUntilAsync(() => balance.HasReport && !balance.IsBusy);
            HeadlessUi.Render(window);

            Assert.True(balance.HasGroups);
            Assert.Equal(2, chartPages);
            var groups = balance.Rows.Where(r => r.Kind == BalanceSheetRowKind.Group).Select(r => r.Name).ToList();
            Assert.Equal(["Activo corriente", "Activo no corriente", "Otras cuentas", "Pasivo corriente", "Capital"], groups);
            var current = balance.Rows.Single(r => r.Name == "Total activo corriente");
            Assert.Equal(13694.55m + 80799.70m, current.Subtotal);
            Assert.True(current.IsGroupTotal);
            Assert.True(current.IsIndentedLine);
            Assert.Equal("Total otras cuentas de activo", balance.Rows.Single(r => r.Name.StartsWith("Total otras", StringComparison.Ordinal)).Name);
            var caja = balance.Rows.Single(r => r.Name == "Caja");
            Assert.True(caja.Indented);
            Assert.True(caja.HasLedger);
            Assert.False(caja.HasSubtotal);

            // Con el patrimonio agrupado, los resultados van en la columna de subtotales.
            var result = balance.Rows.Single(r => r.Name == "Utilidad del ejercicio");
            Assert.Null(result.Partial);
            Assert.Equal(3960.25m, result.Subtotal);
            Assert.Equal("Capital social", balance.Rows.First(r => r.Kind == BalanceSheetRowKind.Line && r.Code == "3.1.1").Name);
            Assert.True(balance.Rows.Single(r => r.Name == "TOTAL ACTIVO").IsDoubleRuled);
            Assert.True(balance.Rows.Single(r => r.Name == "TOTAL PASIVO").IsSectionTotal);
            Assert.True(balance.Rows.Single(r => r.Name == "PASIVO").IsHeading);

            balance.OpenLedgerCommand.Execute(caja.Line);
            Assert.Equal([IdOf("1.1.1.01")], opened);

            var sheet = SheetText(balance.CreateExcelExport()!);
            Assert.Contains("Subtotal USD", sheet, StringComparison.Ordinal);
            Assert.Contains("Activo corriente", sheet, StringComparison.Ordinal);
            Assert.Contains("Total activo no corriente", sheet, StringComparison.Ordinal);

            // Al consultar otra fecha se reutiliza el plan ya leído.
            await balance.LoadCommand.ExecuteAsync(null);
            Assert.Equal(2, chartPages);
            window.Close();
        });
    }

    [Fact]
    public async Task Balance_general_sin_acceso_al_plan_se_muestra_sin_grupos()
    {
        var statement = Statement(0m, 10m);
        var api = Api(request => request.RequestUri!.AbsolutePath == "/api/v1/accounts"
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : Json(statement));
        var balance = new BalanceSheetViewModel(new FinancialStatementsApi(api), time: Clock, chartApi: new AccountingApi(api));
        for (var i = 0; i < 100 && !balance.HasReport; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(balance.HasReport);
        Assert.Null(balance.ErrorMessage);
        Assert.False(balance.HasGroups);
        Assert.DoesNotContain(balance.Rows, r => r.Kind == BalanceSheetRowKind.Group);
        Assert.DoesNotContain("Subtotal USD", SheetText(balance.CreateExcelExport()!), StringComparison.Ordinal);
    }

    private static async Task ExportAsync(UserControl view)
    {
        view.GetType()
            .GetMethod("ExportExcel", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(view, [null, new RoutedEventArgs()]);
        await HeadlessUi.SettleAsync(200);
    }

    [Fact]
    public async Task Descargar_excel_avisa_donde_se_guardo_o_que_no_se_pudo_guardar()
    {
        var original = AccountingReportSaver.Save;
        try
        {
            await HeadlessUi.RunAsync(async () =>
            {
                var saved = new List<string>();
                AccountingReportSaver.Save = (_, file) =>
                {
                    saved.Add(file.FileName);
                    return Task.FromResult<string?>(file.FileName);
                };

                var trial = new TrialBalanceViewModel(new TrialBalanceApi(Api(_ => Json(TrialReport(3, true)))), Clock, companyName: Company);
                var trialView = new TrialBalanceView { DataContext = trial };
                var window = HeadlessUi.Show(trialView);
                await HeadlessUi.WaitUntilAsync(() => trial.HasLines && !trial.IsBusy);
                await ExportAsync(trialView);
                Assert.Equal("Balance de comprobación guardado en balance-de-comprobacion-20261201-20261231.xlsx.", trial.SuccessMessage);

                var balance = new BalanceSheetViewModel(new FinancialStatementsApi(Api(_ => Json(Statement(0m, 10m)))), time: Clock);
                var balanceView = new BalanceSheetView { DataContext = balance };
                window.Content = balanceView;
                await HeadlessUi.WaitUntilAsync(() => balance.HasReport && !balance.IsBusy);
                await ExportAsync(balanceView);
                Assert.Equal("Balance general guardado en balance-general-20261231.xlsx.", balance.SuccessMessage);

                var ledger = Ledger(Api(LedgerServer(3, [])));
                var ledgerView = new GeneralLedgerView { DataContext = ledger };
                window.Content = ledgerView;
                await HeadlessUi.WaitUntilAsync(() => ledger.Movements.Count > 0 && !ledger.IsBusy);
                AccountingReportSaver.Save = (_, _) => throw new IOException("disco lleno");
                await ExportAsync(ledgerView);
                Assert.Equal("No se pudo guardar el archivo de Excel. Elija otra ubicación.", ledger.ErrorMessage);

                AccountingReportSaver.Save = (_, _) => Task.FromResult<string?>(null);
                ledger.ErrorMessage = null;
                await ExportAsync(ledgerView);
                Assert.Null(ledger.SuccessMessage);
                Assert.Null(ledger.ErrorMessage);

                ledgerView.DataContext = null;
                trialView.DataContext = null;
                balanceView.DataContext = null;
                await ExportAsync(ledgerView);
                await ExportAsync(trialView);
                await ExportAsync(balanceView);
                Assert.Equal(2, saved.Count);
                window.Close();
            });
        }
        finally
        {
            AccountingReportSaver.Save = original;
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
