using System.Net;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>
/// Pantalla «Asiento manual» (#36). Las pruebas no tocan la red: el controlador HTTP está
/// simulado. Verifica selección de cuentas movibles, partida doble, estabilidad de OperationId
/// entre reintentos y manejo de rechazos del servidor.
/// </summary>
public sealed class ManualJournalFrontendTests
{
    private static readonly TimeProvider FixedClock = new FakeTimeProvider(new DateTimeOffset(2026, 2, 18, 12, 0, 0, TimeSpan.Zero));

    private static string AccountsPage(string items, int totalCount, int page = 1, int pageSize = 100) =>
        $$"""{"items":[{{items}}],"totalCount":{{totalCount}},"page":{{page}},"pageSize":{{pageSize}}}""";

    private static string Account(string id, string code, string name, bool allowsPosting = true, bool isActive = true) => $$"""
        {"id":"{{id}}","code":"{{code}}","name":"{{name}}","kind":"Asset","normalBalance":"Debit",
         "parentId":null,"allowsPosting":{{(allowsPosting ? "true" : "false")}},"isActive":{{(isActive ? "true" : "false")}}}
        """;

    private static string PostedResponse(string entryId, string operationId, bool alreadyProcessed) => $$"""
        {
          "id":"{{entryId}}",
          "operationId":"{{operationId}}",
          "alreadyProcessed":{{(alreadyProcessed ? "true" : "false")}},
          "entry":{
            "id":"{{entryId}}",
            "accountingDate":"2026-02-18",
            "description":"Ajuste manual",
            "status":"Posted",
            "sourceModule":"accounting",
            "sourceDocumentType":"manual",
            "sourceDocumentId":"{{operationId}}",
            "postedAtUtc":"2026-02-18T12:00:00+00:00",
            "totalDebit":120.50,
            "totalCredit":120.50,
            "lines":[
              {"lineNumber":1,"accountId":"11111111-1111-1111-1111-111111111111","accountCode":"1.1.01","accountName":"Caja","debit":120.50,"credit":0,"memo":"Ingreso"},
              {"lineNumber":2,"accountId":"22222222-2222-2222-2222-222222222222","accountCode":"4.1.01","accountName":"Ventas","debit":0,"credit":120.50,"memo":null}
            ]
          }
        }
        """;

    [Fact]
    public async Task La_carga_filtra_cuentas_activas_movibles_e_inicia_borrador_con_dos_lineas()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return req.RequestUri!.Query.Contains("page=2", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, AccountsPage(Account("33333333-3333-3333-3333-333333333333", "4.1.01", "Ventas"), 101, 2))
                : Json(HttpStatusCode.OK, AccountsPage(
                    Account("11111111-1111-1111-1111-111111111111", "1.1.01", "Caja") + ","
                    + Account("22222222-2222-2222-2222-222222222222", "1.1", "Grupo", allowsPosting: false),
                    101));
        });

        await vm.LoadAccountsCommand.ExecutionTask!;

        Assert.Equal(["/api/v1/accounts?page=1&pageSize=100&isActive=true", "/api/v1/accounts?page=2&pageSize=100&isActive=true"], urls);
        Assert.Equal(["1.1.01", "4.1.01"], vm.SelectableAccounts.Select(a => a.Code));
        Assert.Equal(2, vm.Lines.Count);
        Assert.NotEqual(Guid.Empty, vm.OperationId);
        Assert.Equal(new DateTime(2026, 2, 18), vm.AccountingDate);
    }

    [Fact]
    public async Task Sin_permiso_de_lectura_de_cuentas_no_llama_al_plan_y_permite_ingresar_codigo()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.AbsolutePath);
            using var doc = JsonDocument.Parse(req.Content!.ReadAsStringAsync().Result);
            var opId = doc.RootElement.GetProperty("operationId").GetString()!;
            return Json(HttpStatusCode.Created, PostedResponse("44444444-4444-4444-4444-444444444444", opId, false));
        }, canReadAccounts: false);

        Assert.Empty(urls);
        vm.Description = "Ajuste con código directo";
        vm.Lines[0].AccountCode = "1.1.01";
        vm.Lines[0].DebitText = "120.50";
        vm.Lines[1].AccountCode = "4.1.01";
        vm.Lines[1].CreditText = "120.50";

        await vm.PostCommand.ExecuteAsync(null);

        Assert.Equal(["/api/v1/accounting/manual-entries"], urls);
        Assert.NotNull(vm.LastPosted);
    }

    [Fact]
    public async Task Un_asiento_desbalanceado_o_incompleto_avisa_sin_llamar_a_la_API()
    {
        var postCalls = 0;
        var vm = CreateViewModel(req =>
        {
            if (req.Method == HttpMethod.Post)
            {
                postCalls++;
            }

            return Json(HttpStatusCode.OK, AccountsPage(
                Account("11111111-1111-1111-1111-111111111111", "1.1.01", "Caja") + ","
                + Account("22222222-2222-2222-2222-222222222222", "4.1.01", "Ventas"), 2));
        });
        await vm.LoadAccountsCommand.ExecutionTask!;

        await vm.PostCommand.ExecuteAsync(null);
        Assert.NotNull(vm.DescriptionError);
        Assert.Equal(0, postCalls);

        vm.Description = "Descuadrado";
        vm.Lines[0].SelectedAccount = vm.SelectableAccounts[0];
        vm.Lines[0].DebitText = "100.00";
        vm.Lines[1].SelectedAccount = vm.SelectableAccounts[1];
        vm.Lines[1].CreditText = "80.00";

        Assert.False(vm.IsBalanced);
        await vm.PostCommand.ExecuteAsync(null);
        Assert.Contains("Partida doble incumplida", vm.LinesError!, StringComparison.Ordinal);
        Assert.Equal(0, postCalls);
    }

    [Fact]
    public async Task El_identificador_de_operacion_se_conserva_entre_reintentos_y_cambia_solo_en_nuevo_asiento()
    {
        var sentOperations = new List<Guid>();
        var attempt = 0;
        var vm = CreateViewModel(req =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, AccountsPage(
                    Account("11111111-1111-1111-1111-111111111111", "1.1.01", "Caja") + ","
                    + Account("22222222-2222-2222-2222-222222222222", "4.1.01", "Ventas"), 2));
            }

            using var doc = JsonDocument.Parse(req.Content!.ReadAsStringAsync().Result);
            var opId = doc.RootElement.GetProperty("operationId").GetGuid();
            sentOperations.Add(opId);
            attempt++;

            return attempt switch
            {
                1 => Json(HttpStatusCode.UnprocessableEntity, """
                    {"code":"period_closed","title":"Regla de negocio","detail":"El período 2026-02 está cerrado."}
                    """),
                2 => Json(HttpStatusCode.Created, PostedResponse("55555555-5555-5555-5555-555555555555", opId.ToString("D"), false)),
                3 => Json(HttpStatusCode.OK, PostedResponse("55555555-5555-5555-5555-555555555555", opId.ToString("D"), true)),
                _ => Json(HttpStatusCode.Created, PostedResponse("66666666-6666-6666-6666-666666666666", opId.ToString("D"), false)),
            };
        });
        await vm.LoadAccountsCommand.ExecutionTask!;

        var firstOp = vm.OperationId;
        vm.Description = "Ajuste mensual";
        vm.Lines[0].SelectedAccount = vm.SelectableAccounts[0];
        vm.Lines[0].DebitText = "120.50";
        vm.Lines[1].SelectedAccount = vm.SelectableAccounts[1];
        vm.Lines[1].CreditText = "120.50";

        // Intento 1 rechazado -> conserva OperationId.
        await vm.PostCommand.ExecuteAsync(null);
        Assert.Equal("El período 2026-02 está cerrado.", vm.ErrorMessage);
        Assert.Null(vm.LastPosted);
        Assert.Equal(firstOp, vm.OperationId);

        // Intento 2 (reintento tras reabrir) -> envía el mismo OperationId y registra el asiento.
        await vm.PostCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.LastPosted!.AlreadyProcessed);
        Assert.Contains("Asiento manual contabilizado", vm.SuccessMessage!, StringComparison.Ordinal);

        // Intento 3 (reintento sin "Nuevo asiento") -> confirma el mismo asiento sin duplicar.
        await vm.PostCommand.ExecuteAsync(null);
        Assert.True(vm.LastPosted!.AlreadyProcessed);
        Assert.Contains("sin duplicar", vm.SuccessMessage!, StringComparison.Ordinal);

        Assert.Equal([firstOp, firstOp, firstOp], sentOperations);

        // Nuevo asiento sí genera una nueva OperationId.
        vm.NewEntryCommand.Execute(null);
        Assert.NotEqual(firstOp, vm.OperationId);
        Assert.Null(vm.LastPosted);
    }

    [Fact]
    public async Task Agregar_y_quitar_lineas_respeta_el_minimo_de_dos()
    {
        var vm = CreateViewModel(_ => Json(HttpStatusCode.OK, AccountsPage(string.Empty, 0)));
        await vm.LoadAccountsCommand.ExecutionTask!;

        vm.RemoveLineCommand.Execute(vm.Lines[0]);
        Assert.Equal(2, vm.Lines.Count);
        Assert.Contains("al menos dos líneas", vm.LinesError!, StringComparison.Ordinal);

        vm.AddLineCommand.Execute(null);
        Assert.Equal(3, vm.Lines.Count);
        vm.RemoveLineCommand.Execute(vm.Lines[2]);
        Assert.Equal(2, vm.Lines.Count);
    }

    [Theory]
    [InlineData("10,50", 10.50)]
    [InlineData("10.50", 10.50)]
    [InlineData("10,5", 10.5)]
    [InlineData("1250", 1250)]
    public async Task Admite_punto_o_coma_decimal_y_envia_el_importe_exacto(string typedAmount, decimal expected)
    {
        decimal sentDebit = 0m;
        decimal sentCredit = 0m;
        var vm = CreateViewModel(req =>
        {
            if (req.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, AccountsPage(
                    Account("11111111-1111-1111-1111-111111111111", "1.1.01", "Caja") + ","
                    + Account("22222222-2222-2222-2222-222222222222", "4.1.01", "Ventas"), 2));
            }

            using var doc = JsonDocument.Parse(req.Content!.ReadAsStringAsync().Result);
            var lines = doc.RootElement.GetProperty("lines");
            sentDebit = lines[0].GetProperty("debit").GetDecimal();
            sentCredit = lines[1].GetProperty("credit").GetDecimal();
            var opId = doc.RootElement.GetProperty("operationId").GetString()!;
            return Json(HttpStatusCode.Created, PostedResponse("77777777-7777-7777-7777-777777777777", opId, false));
        });
        await vm.LoadAccountsCommand.ExecutionTask!;

        vm.Description = "Prueba formato decimal";
        vm.Lines[0].SelectedAccount = vm.SelectableAccounts[0];
        vm.Lines[0].DebitText = typedAmount;
        vm.Lines[1].SelectedAccount = vm.SelectableAccounts[1];
        vm.Lines[1].CreditText = typedAmount;

        Assert.False(vm.HasInvalidAmounts);
        Assert.True(vm.IsBalanced);
        Assert.Equal(expected, vm.TotalDebit);
        Assert.Equal(expected, vm.TotalCredit);

        await vm.PostCommand.ExecuteAsync(null);

        Assert.Equal(expected, sentDebit);
        Assert.Equal(expected, sentCredit);
        Assert.Null(vm.LinesError);
    }

    [Theory]
    [InlineData("1,000.50")]
    [InlineData("1.000,50")]
    [InlineData("1,234")]
    [InlineData("1,000,00")]
    [InlineData("10.123")]
    [InlineData("10,123")]
    [InlineData("10.")]
    [InlineData(",50")]
    [InlineData("-10.50")]
    public async Task Rechaza_entradas_ambiguas_o_con_mas_de_dos_decimales_sin_llamar_a_la_API(string invalidText)
    {
        Assert.False(ManualJournalLineDraft.TryParseAmount(invalidText, out _));

        var postCalls = 0;
        var vm = CreateViewModel(req =>
        {
            if (req.Method == HttpMethod.Post)
            {
                postCalls++;
            }

            return Json(HttpStatusCode.OK, AccountsPage(
                Account("11111111-1111-1111-1111-111111111111", "1.1.01", "Caja") + ","
                + Account("22222222-2222-2222-2222-222222222222", "4.1.01", "Ventas"), 2));
        });
        await vm.LoadAccountsCommand.ExecutionTask!;

        vm.Description = "Formato ambiguo";
        vm.Lines[0].SelectedAccount = vm.SelectableAccounts[0];
        vm.Lines[0].DebitText = invalidText;
        vm.Lines[1].SelectedAccount = vm.SelectableAccounts[1];
        vm.Lines[1].CreditText = "10.50";

        Assert.True(vm.HasInvalidAmounts);
        Assert.False(vm.IsBalanced);
        Assert.Contains("sin separadores de miles", vm.BalanceSummaryLabel, StringComparison.Ordinal);

        await vm.PostCommand.ExecuteAsync(null);

        Assert.Equal(0, postCalls);
        Assert.NotNull(vm.LinesError);
    }

    [Theory]
    [InlineData("2026-12-01T01:00:00Z", 2026, 11, 30)]
    [InlineData("2026-12-01T05:00:00Z", 2026, 12, 1)]
    [InlineData("2027-01-01T04:59:59Z", 2026, 12, 31)]
    [InlineData("2027-01-01T05:00:00Z", 2027, 1, 1)]
    public void La_fecha_predeterminada_usa_la_hora_local_de_Ecuador_en_limites_de_dia_mes_y_ano(
        string utcIso, int expectedYear, int expectedMonth, int expectedDay)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse(utcIso));
        var vm = CreateViewModel(_ => Json(HttpStatusCode.OK, AccountsPage(string.Empty, 0)), clock: clock);

        Assert.Equal(new DateTime(expectedYear, expectedMonth, expectedDay), vm.AccountingDate);
    }

    private static ManualJournalViewModel CreateViewModel(
        Func<HttpRequestMessage, HttpResponseMessage> responder,
        bool canPost = true,
        bool canReadAccounts = true,
        TimeProvider? clock = null)
    {
        var permissions = new List<string>();
        if (canPost)
        {
            permissions.Add("accounting.entries.post");
        }

        if (canReadAccounts)
        {
            permissions.Add("accounting.accounts.read");
        }

        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Empresa ficticia");
        session.SetTenantDetails(permissions, ["accounting"]);

        var api = new ErpApiClient(new HttpClient(new StubHandler(responder)) { BaseAddress = new Uri("https://api.test/") });
        return new ManualJournalViewModel(new ManualJournalApi(api), new AccountingApi(api), session, clock ?? FixedClock);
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
