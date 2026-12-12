using System.Net;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>
/// Pantalla «Períodos contables» (ACC-04, #36). No toca la red: el controlador
/// HTTP está simulado. El servidor sigue siendo la autoridad; aquí se comprueba lo que ve y envía
/// la UI, incluido el aviso de bloqueo de nuevos asientos al cerrar un período.
/// </summary>
public sealed class PeriodsFrontendTests
{
    private static string Period(string id, string name, string start, string end, string status = "Open", string? reason = null) =>
        $$"""
        {"id":"{{id}}","name":"{{name}}","startDate":"{{start}}","endDate":"{{end}}","status":"{{status}}",
         "createdAtUtc":"2026-11-29T10:00:00+00:00","closedAtUtc":{{(status == "Closed" ? "\"2026-11-29T11:00:00+00:00\"" : "null")}},
         "reopenedAtUtc":null,"lastReason":{{(reason is null ? "null" : $"\"{reason}\"")}}}
        """;

    private static string Page(string items, int totalCount, int page = 1, int pageSize = 20) =>
        $$"""{"items":[{{items}}],"totalCount":{{totalCount}},"page":{{page}},"pageSize":{{pageSize}}}""";

    private const string Noviembre = "11111111-1111-1111-1111-111111111111";
    private const string Octubre = "22222222-2222-2222-2222-222222222222";

    [Fact]
    public async Task La_carga_lista_los_periodos_con_sus_etiquetas_y_pagina()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return Json(HttpStatusCode.OK, Page(
                Period(Noviembre, "2026-11", "2026-11-01", "2026-11-30") + ","
                + Period(Octubre, "2026-10", "2026-10-01", "2026-10-31", "Closed", "cierre mensual"),
                25));
        });

        await vm.LoadCommand.ExecutionTask!;

        Assert.Equal("/api/v1/accounting/periods?page=1&pageSize=20", Assert.Single(urls));
        Assert.Equal(2, vm.Periods.Count);
        Assert.Equal("Abierto", vm.Periods[0].StatusLabel);
        Assert.Equal("01/11/2026 a 30/11/2026", vm.Periods[0].RangeLabel);
        Assert.True(vm.Periods[0].IsOpen);
        Assert.Equal("Cerrado", vm.Periods[1].StatusLabel);
        Assert.Equal("cierre mensual", vm.Periods[1].LastReasonLabel);
        Assert.False(vm.Periods[1].IsOpen);
        Assert.Equal(25, vm.TotalCount);
        Assert.Equal(2, vm.TotalPages);
        Assert.False(vm.IsEmpty);
        Assert.True(vm.CanGoNext);
        Assert.False(vm.CanGoPrevious);
        Assert.Contains("25 período(s)", vm.PageLabel, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sin_periodos_la_pantalla_lo_dice_en_lugar_de_mostrar_una_tabla_vacia()
    {
        var vm = CreateViewModel(_ => Json(HttpStatusCode.OK, Page(string.Empty, 0)));

        await vm.LoadCommand.ExecutionTask!;

        Assert.Empty(vm.Periods);
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task El_cierre_envia_el_motivo_opcional_e_informa_el_bloqueo_de_nuevos_asientos()
    {
        var sent = new List<(string Path, string Body)>();
        var vm = CreateViewModel(req => Respond(req, sent, "Closed"));
        await vm.LoadCommand.ExecutionTask!;

        vm.AskTransitionCommand.Execute(vm.Periods[0]);
        Assert.True(vm.IsTransitioning);
        Assert.False(vm.IsReasonRequired);
        Assert.Contains("No se podrán registrar asientos nuevos", vm.TransitionMessage, StringComparison.Ordinal);
        await vm.ConfirmTransitionCommand.ExecuteAsync(null);

        var call = Assert.Single(sent, s => s.Path.EndsWith("/close", StringComparison.Ordinal));
        using var body = JsonDocument.Parse(call.Body);
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("reason").ValueKind);
        Assert.False(vm.IsTransitioning);
        Assert.Contains("No se admitirán asientos nuevos", vm.SuccessMessage!, StringComparison.Ordinal);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task El_motivo_escrito_al_cerrar_viaja_recortado()
    {
        var sent = new List<(string Path, string Body)>();
        var vm = CreateViewModel(req => Respond(req, sent, "Closed"));
        await vm.LoadCommand.ExecutionTask!;

        vm.AskTransitionCommand.Execute(vm.Periods[0]);
        vm.Reason = "  cierre de noviembre  ";
        await vm.ConfirmTransitionCommand.ExecuteAsync(null);

        var call = Assert.Single(sent, s => s.Path.EndsWith("/close", StringComparison.Ordinal));
        using var body = JsonDocument.Parse(call.Body);
        Assert.Equal("cierre de noviembre", body.RootElement.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Reabrir_sin_motivo_no_llega_al_servidor()
    {
        var sent = new List<(string Path, string Body)>();
        var vm = CreateViewModel(req => Respond(req, sent, "Open", listStatus: "Closed"));
        await vm.LoadCommand.ExecutionTask!;

        vm.AskTransitionCommand.Execute(vm.Periods[0]);
        Assert.True(vm.IsReasonRequired);
        vm.Reason = "   ";
        await vm.ConfirmTransitionCommand.ExecuteAsync(null);

        Assert.Equal("Indique el motivo de la reapertura del período.", vm.ReasonError);
        Assert.DoesNotContain(sent, s => s.Path.EndsWith("/reopen", StringComparison.Ordinal));
        Assert.True(vm.IsTransitioning);

        vm.Reason = "ajuste pedido por gerencia";
        await vm.ConfirmTransitionCommand.ExecuteAsync(null);

        var call = Assert.Single(sent, s => s.Path.EndsWith("/reopen", StringComparison.Ordinal));
        using var body = JsonDocument.Parse(call.Body);
        Assert.Equal("ajuste pedido por gerencia", body.RootElement.GetProperty("reason").GetString());
        Assert.False(vm.IsTransitioning);
        Assert.Contains("reabierto", vm.SuccessMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelar_la_transicion_no_envia_nada()
    {
        var sent = new List<(string Path, string Body)>();
        var vm = CreateViewModel(req => Respond(req, sent, "Closed"));
        await vm.LoadCommand.ExecutionTask!;

        vm.AskTransitionCommand.Execute(vm.Periods[0]);
        vm.Reason = "sin confirmar";
        vm.CancelTransitionCommand.Execute(null);

        Assert.False(vm.IsTransitioning);
        Assert.Equal(string.Empty, vm.Reason);
        Assert.DoesNotContain(sent, s => s.Path.Contains("/close", StringComparison.Ordinal));
    }

    [Fact]
    public async Task La_generacion_anual_informa_lo_creado_y_lo_que_ya_existia()
    {
        var sent = new List<(string Path, string Body)>();
        var vm = CreateViewModel(req =>
        {
            if (req.Method == HttpMethod.Post)
            {
                Record(req, sent);
                return Json(HttpStatusCode.OK, $$"""
                    {"year":2027,"created":11,"skipped":1,"periods":[{{Period(Noviembre, "2027-11", "2027-11-01", "2027-11-30")}}]}
                    """);
            }

            return Json(HttpStatusCode.OK, Page(Period(Noviembre, "2027-11", "2027-11-01", "2027-11-30"), 12));
        });
        await vm.LoadCommand.ExecutionTask!;

        vm.Year = 2027;
        await vm.GenerateYearCommand.ExecuteAsync(null);

        var call = Assert.Single(sent, s => s.Path.EndsWith("/generate-year", StringComparison.Ordinal));
        using var body = JsonDocument.Parse(call.Body);
        Assert.Equal(2027, body.RootElement.GetProperty("year").GetInt32());
        Assert.Contains("11 período(s) creados", vm.SuccessMessage!, StringComparison.Ordinal);
        Assert.Contains("1 ya existentes", vm.SuccessMessage!, StringComparison.Ordinal);
        Assert.Contains("se dejaron tal como estaban", vm.SuccessMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Un_ano_fuera_de_rango_se_detiene_en_la_pantalla()
    {
        var sent = new List<(string Path, string Body)>();
        var vm = CreateViewModel(req => Respond(req, sent, "Closed"));
        await vm.LoadCommand.ExecutionTask!;

        vm.Year = 1999;
        await vm.GenerateYearCommand.ExecuteAsync(null);
        await vm.CreateMonthCommand.ExecuteAsync(null);

        Assert.NotNull(vm.FormError);
        Assert.DoesNotContain(sent, s => s.Path.Contains("generate-year", StringComparison.Ordinal));
        Assert.DoesNotContain(sent, s => s.Path.EndsWith("/periods", StringComparison.Ordinal) && s.Body.Length > 0);
    }

    [Fact]
    public async Task El_historial_muestra_accion_motivo_y_usuario()
    {
        var vm = CreateViewModel(req => req.RequestUri!.AbsolutePath.EndsWith("/history", StringComparison.Ordinal)
            ? Json(HttpStatusCode.OK, $$"""
                [
                  {"id":"33333333-3333-3333-3333-333333333333","periodId":"{{Noviembre}}","action":"Created",
                   "reason":null,"atUtc":"2026-11-29T10:00:00+00:00","byUser":"44444444-4444-4444-4444-444444444444"},
                  {"id":"55555555-5555-5555-5555-555555555555","periodId":"{{Noviembre}}","action":"Closed",
                   "reason":"cierre mensual","atUtc":"2026-11-29T11:00:00+00:00","byUser":null}
                ]
                """)
            : Json(HttpStatusCode.OK, Page(Period(Noviembre, "2026-11", "2026-11-01", "2026-11-30"), 1)));
        await vm.LoadCommand.ExecutionTask!;

        await vm.ShowHistoryCommand.ExecuteAsync(vm.Periods[0]);

        Assert.Equal("Historial de «2026-11»", vm.HistoryTitle);
        Assert.Equal(2, vm.History.Count);
        Assert.Equal("Creado", vm.History[0].ActionLabel);
        Assert.Equal("Sin motivo", vm.History[0].ReasonLabel);
        Assert.Equal("44444444-4444-4444-4444-444444444444", vm.History[0].UserLabel);
        Assert.Equal("Cerrado", vm.History[1].ActionLabel);
        Assert.Equal("cierre mensual", vm.History[1].ReasonLabel);
        Assert.Equal("No registrado", vm.History[1].UserLabel);

        vm.CloseHistoryCommand.Execute(null);

        Assert.Empty(vm.History);
        Assert.Null(vm.SelectedPeriod);
    }

    [Fact]
    public async Task Sin_permiso_de_cierre_la_pantalla_solo_consulta()
    {
        var sent = new List<(string Path, string Body)>();
        var vm = CreateViewModel(req => Respond(req, sent, "Closed"), canAdminister: false);
        await vm.LoadCommand.ExecutionTask!;

        vm.AskTransitionCommand.Execute(vm.Periods[0]);
        await vm.CreateMonthCommand.ExecuteAsync(null);
        await vm.GenerateYearCommand.ExecuteAsync(null);

        Assert.False(vm.CanAdminister);
        Assert.False(vm.IsTransitioning);
        Assert.All(sent, s => Assert.StartsWith("/api/v1/accounting/periods?", s.Path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Un_error_del_servidor_se_muestra_y_el_periodo_no_cambia_en_la_pantalla()
    {
        var vm = CreateViewModel(req => req.Method == HttpMethod.Post
            ? Json(HttpStatusCode.Conflict, """{"code":"period_already_closed","message":"El período «2026-11» ya está cerrado."}""")
            : Json(HttpStatusCode.OK, Page(Period(Noviembre, "2026-11", "2026-11-01", "2026-11-30"), 1)));
        await vm.LoadCommand.ExecutionTask!;

        vm.AskTransitionCommand.Execute(vm.Periods[0]);
        await vm.ConfirmTransitionCommand.ExecuteAsync(null);

        Assert.NotNull(vm.ErrorMessage);
        Assert.Null(vm.SuccessMessage);
        Assert.True(vm.Periods[0].IsOpen);
    }

    private static HttpResponseMessage Respond(
        HttpRequestMessage req, List<(string Path, string Body)> sent, string transitionStatus, string listStatus = "Open")
    {
        if (req.Method == HttpMethod.Post)
        {
            Record(req, sent);
            return Json(HttpStatusCode.OK, Period(Noviembre, "2026-11", "2026-11-01", "2026-11-30", transitionStatus, "motivo"));
        }

        Record(req, sent);
        return Json(HttpStatusCode.OK, Page(Period(Noviembre, "2026-11", "2026-11-01", "2026-11-30", listStatus), 1));
    }

    private static void Record(HttpRequestMessage req, List<(string Path, string Body)> sent) =>
        sent.Add((req.RequestUri!.PathAndQuery,
            req.Content is null ? string.Empty : req.Content.ReadAsStringAsync().GetAwaiter().GetResult()));

    private static SessionState Session(bool canAdminister)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Empresa ficticia");
        session.SetTenantDetails(
            canAdminister
                ? ["accounting.entries.read", "accounting.periods.close"]
                : ["accounting.entries.read"],
            ["accounting"]);
        return session;
    }

    private static PeriodsViewModel CreateViewModel(
        Func<HttpRequestMessage, HttpResponseMessage> responder, bool canAdminister = true)
    {
        var api = new ErpApiClient(new HttpClient(new StubHandler(responder)) { BaseAddress = new Uri("https://api.test/") });
        return new PeriodsViewModel(new PeriodsApi(api), Session(canAdminister));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
