using System.Globalization;
using System.Net;
using System.Text;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Shared.Api;

namespace ERP.UnitTests.Frontend;

/// <summary>
/// Pantalla «Balance de comprobación» (#36). No toca la red: el controlador HTTP está simulado.
/// </summary>
public sealed class TrialBalanceFrontendTests
{
    private static readonly TimeProvider FixedClock = new FakeTimeProvider(new DateTimeOffset(2026, 2, 18, 12, 0, 0, TimeSpan.Zero));

    private static string ReportJson(
        string from = "2026-02-01",
        string to = "2026-02-28",
        string? linesJson = null,
        bool isBalanced = true,
        int beforeCount = 1,
        int periodCount = 2)
    {
        var items = linesJson ?? """
            [
              {
                "accountId":"11111111-1111-1111-1111-111111111111",
                "code":"1.1.01",
                "name":"Caja",
                "kind":"Asset",
                "normalBalance":"Debit",
                "allowsPosting":true,
                "isActive":true,
                "openingDebit":100.00,
                "openingCredit":0.00,
                "openingDebtorBalance":100.00,
                "openingCreditorBalance":0.00,
                "periodDebit":50.00,
                "periodCredit":20.00,
                "closingDebit":150.00,
                "closingCredit":20.00,
                "closingDebtorBalance":130.00,
                "closingCreditorBalance":0.00,
                "naturalClosingBalance":130.00
              },
              {
                "accountId":"22222222-2222-2222-2222-222222222222",
                "code":"4.1.01",
                "name":"Ventas",
                "kind":"Income",
                "normalBalance":"Credit",
                "allowsPosting":true,
                "isActive":true,
                "openingDebit":0.00,
                "openingCredit":100.00,
                "openingDebtorBalance":0.00,
                "openingCreditorBalance":100.00,
                "periodDebit":20.00,
                "periodCredit":50.00,
                "closingDebit":20.00,
                "closingCredit":150.00,
                "closingDebtorBalance":0.00,
                "closingCreditorBalance":130.00,
                "naturalClosingBalance":130.00
              }
            ]
            """;

        var totals = linesJson == "[]"
            ? """
              {"openingDebit":0,"openingCredit":0,"openingDebtorBalance":0,"openingCreditorBalance":0,
               "periodDebit":0,"periodCredit":0,"closingDebit":0,"closingCredit":0,"closingDebtorBalance":0,"closingCreditorBalance":0}
              """
            : """
              {"openingDebit":100.00,"openingCredit":100.00,"openingDebtorBalance":100.00,"openingCreditorBalance":100.00,
               "periodDebit":70.00,"periodCredit":70.00,"closingDebit":170.00,"closingCredit":170.00,
               "closingDebtorBalance":130.00,"closingCreditorBalance":130.00}
              """;

        return $$"""
            {
              "from":"{{from}}",
              "to":"{{to}}",
              "accountFilter":null,
              "includeZeroAccounts":false,
              "items":{{items}},
              "totals":{{totals}},
              "reconciliation":{
                "entriesBeforeFromCount":{{beforeCount}},
                "entriesInPeriodCount":{{periodCount}},
                "totalEntriesUpToToCount":{{beforeCount + periodCount}},
                "ledgerTotals":{{totals}},
                "isBalanced":{{(isBalanced ? "true" : "false")}}
              }
            }
            """;
    }

    [Fact]
    public async Task La_carga_inicial_consulta_el_mes_en_curso_y_proyecta_saldos_y_conciliacion()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return Json(HttpStatusCode.OK, ReportJson());
        });

        await vm.LoadCommand.ExecutionTask!;

        Assert.Equal("/api/v1/accounting/trial-balance?from=2026-02-01&to=2026-02-28", Assert.Single(urls));
        Assert.Equal(2, vm.Lines.Count);
        Assert.Equal("Deudora", vm.Lines[0].NatureLabel);
        Assert.Equal("Acreedora", vm.Lines[1].NatureLabel);
        Assert.Equal(130m.ToString("N2", CultureInfo.CurrentCulture), vm.Lines[0].ClosingDebtorLabel);
        Assert.Equal(70m.ToString("N2", CultureInfo.CurrentCulture), vm.Totals!.PeriodDebitLabel);
        Assert.True(vm.HasReport);
        Assert.True(vm.HasLines);
        Assert.False(vm.IsEmpty);
        Assert.Contains("Libro diario cuadrado: 3 asiento(s)", vm.ReconciliationLabel, StringComparison.Ordinal);
        Assert.Contains("2 cuenta(s)", vm.RangeSummaryLabel, StringComparison.Ordinal);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task Los_filtros_de_fechas_cuenta_y_cuentas_en_cero_viajan_en_la_consulta()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return Json(HttpStatusCode.OK, ReportJson("2026-01-01", "2026-03-31"));
        });
        await vm.LoadCommand.ExecutionTask!;

        vm.From = new DateTime(2026, 1, 1);
        vm.To = new DateTime(2026, 3, 31);
        vm.AccountFilter = " Caja ";
        vm.IncludeZeroAccounts = true;

        await vm.FilterCommand.ExecuteAsync(null);

        Assert.Equal(
            "/api/v1/accounting/trial-balance?from=2026-01-01&to=2026-03-31&account=Caja&includeZero=true",
            urls[^1]);
    }

    [Fact]
    public async Task Un_rango_invertido_o_incompleto_avisa_sin_llamar_a_la_API()
    {
        var calls = 0;
        var vm = CreateViewModel(_ =>
        {
            calls++;
            return Json(HttpStatusCode.OK, ReportJson());
        });
        await vm.LoadCommand.ExecutionTask!;
        calls = 0;

        vm.From = new DateTime(2026, 4, 1);
        vm.To = new DateTime(2026, 3, 1);
        await vm.FilterCommand.ExecuteAsync(null);

        Assert.Equal("La fecha inicial no puede ser posterior a la final.", vm.FilterError);
        Assert.Equal(0, calls);

        vm.From = null;
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.Equal("Indique tanto la fecha inicial como la final.", vm.FilterError);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Sin_filas_marca_vacio_sin_ocultar_la_conciliacion()
    {
        var vm = CreateViewModel(_ => Json(HttpStatusCode.OK, ReportJson(linesJson: "[]", beforeCount: 0, periodCount: 0)));

        await vm.LoadCommand.ExecutionTask!;

        Assert.Empty(vm.Lines);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasLines);
        Assert.True(vm.HasReport);
        Assert.Contains("0 asiento(s)", vm.ReconciliationLabel, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Restablecer_vuelve_al_mes_actual_y_limpia_filtros()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return Json(HttpStatusCode.OK, ReportJson());
        });
        await vm.LoadCommand.ExecutionTask!;

        vm.From = new DateTime(2025, 1, 1);
        vm.To = new DateTime(2025, 12, 31);
        vm.AccountFilter = "Ventas";
        vm.IncludeZeroAccounts = true;

        await vm.ClearFiltersCommand.ExecuteAsync(null);

        Assert.Null(vm.AccountFilter);
        Assert.False(vm.IncludeZeroAccounts);
        Assert.Null(vm.FilterError);
        Assert.Equal("/api/v1/accounting/trial-balance?from=2026-02-01&to=2026-02-28", urls[^1]);
    }

    [Theory]
    [InlineData("2026-12-01T01:00:00Z", "2026-11-01", "2026-11-30")]
    [InlineData("2026-12-01T05:00:00Z", "2026-12-01", "2026-12-31")]
    [InlineData("2027-01-01T04:59:59Z", "2026-12-01", "2026-12-31")]
    [InlineData("2027-01-01T05:00:00Z", "2027-01-01", "2027-01-31")]
    public async Task El_rango_predeterminado_usa_la_fecha_local_de_Ecuador_en_limites_de_dia_mes_y_ano(
        string utcIso, string expectedFrom, string expectedTo)
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return Json(HttpStatusCode.OK, ReportJson(expectedFrom, expectedTo));
        }, new FakeTimeProvider(DateTimeOffset.Parse(utcIso)));

        await vm.LoadCommand.ExecutionTask!;

        Assert.Equal(DateOnly.Parse(expectedFrom).ToDateTime(TimeOnly.MinValue), vm.From);
        Assert.Equal(DateOnly.Parse(expectedTo).ToDateTime(TimeOnly.MinValue), vm.To);
        Assert.Equal($"/api/v1/accounting/trial-balance?from={expectedFrom}&to={expectedTo}", Assert.Single(urls));
    }

    [Fact]
    public async Task Ver_mayor_conserva_el_rango_aplicado_aunque_se_editen_fechas_o_falle_una_consulta()
    {
        var opened = new List<(Guid AccountId, DateOnly From, DateOnly To)>();
        var failNext = false;
        var vm = CreateViewModel(req =>
        {
            if (failNext)
            {
                return Json(HttpStatusCode.InternalServerError, """{"detail":"Error temporal"}""");
            }

            return Json(HttpStatusCode.OK, ReportJson("2026-02-01", "2026-02-28"));
        }, openLedger: (id, from, to) => opened.Add((id, from, to)));

        await vm.LoadCommand.ExecutionTask!;

        // 1) Se editan fechas a marzo sin consultar: «Ver mayor» debe abrir febrero.
        vm.From = new DateTime(2026, 3, 1);
        vm.To = new DateTime(2026, 3, 31);
        vm.OpenLedgerCommand.Execute(vm.Lines[0]);
        Assert.Equal((vm.Lines[0].AccountId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)), opened[^1]);

        // 2) Consulta inválida o fallida tampoco altera el rango asociado a las filas vigentes.
        vm.From = new DateTime(2026, 4, 1);
        vm.To = new DateTime(2026, 3, 1);
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.NotNull(vm.FilterError);
        vm.OpenLedgerCommand.Execute(vm.Lines[0]);
        Assert.Equal((vm.Lines[0].AccountId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)), opened[^1]);

        failNext = true;
        vm.From = new DateTime(2026, 3, 1);
        vm.To = new DateTime(2026, 3, 31);
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ErrorMessage);
        vm.OpenLedgerCommand.Execute(vm.Lines[0]);
        Assert.Equal((vm.Lines[0].AccountId, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)), opened[^1]);
    }

    private static TrialBalanceViewModel CreateViewModel(
        Func<HttpRequestMessage, HttpResponseMessage> responder,
        TimeProvider? clock = null,
        Action<Guid, DateOnly, DateOnly>? openLedger = null)
    {
        var api = new ErpApiClient(new HttpClient(new StubHandler(responder)) { BaseAddress = new Uri("https://api.test/") });
        return new TrialBalanceViewModel(new TrialBalanceApi(api), clock ?? FixedClock, openLedger);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
