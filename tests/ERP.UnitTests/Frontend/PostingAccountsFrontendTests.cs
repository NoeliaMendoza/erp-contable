using System.Net;
using System.Text;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>
/// Pantalla «Cuentas por operación» (ACC-04). Las pruebas no tocan la red: el controlador HTTP está
/// simulado. El servidor sigue siendo la autoridad; aquí solo se comprueba lo que ve y envía la UI.
/// </summary>
public sealed class PostingAccountsFrontendTests
{
    private const string Unconfigured = """
        [
          {"function":"Cash","accountId":null,"accountCode":null,"accountName":null,"isActive":null,"allowsPosting":null,"isUsable":false,"updatedAtUtc":null},
          {"function":"Revenue","accountId":null,"accountCode":null,"accountName":null,"isActive":null,"allowsPosting":null,"isUsable":false,"updatedAtUtc":null}
        ]
        """;

    private static string Configured(string code, string name, bool usable = true) => $$"""
        [
          {"function":"Cash","accountId":"11111111-1111-1111-1111-111111111111","accountCode":"{{code}}",
           "accountName":"{{name}}","isActive":{{(usable ? "true" : "false")}},"allowsPosting":true,
           "isUsable":{{(usable ? "true" : "false")}},"updatedAtUtc":"2026-11-28T10:00:00+00:00"},
          {"function":"Revenue","accountId":null,"accountCode":null,"accountName":null,"isActive":null,
           "allowsPosting":null,"isUsable":false,"updatedAtUtc":null}
        ]
        """;

    private static string AccountsPage(string items, int totalCount, int page = 1, int pageSize = 100) =>
        $$"""{"items":[{{items}}],"totalCount":{{totalCount}},"page":{{page}},"pageSize":{{pageSize}}}""";

    private static string Account(string id, string code, string name, bool allowsPosting = true, bool isActive = true) => $$"""
        {"id":"{{id}}","code":"{{code}}","name":"{{name}}","kind":"Asset","normalBalance":"Debit",
         "parentId":null,"allowsPosting":{{(allowsPosting ? "true" : "false")}},"isActive":{{(isActive ? "true" : "false")}}}
        """;

    [Fact]
    public async Task La_carga_lista_las_funciones_y_distingue_los_tres_estados()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return req.RequestUri!.AbsolutePath.Contains("posting-accounts", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, Configured("1.1.01", "Caja", usable: false))
                : Json(HttpStatusCode.OK, AccountsPage(Account("22222222-2222-2222-2222-222222222222", "1.1.01", "Caja"), 1));
        });

        await vm.LoadCommand.ExecutionTask!;

        Assert.Equal("/api/v1/accounting/posting-accounts", urls[0]);
        Assert.Equal(2, vm.Functions.Count);
        var cash = vm.Functions[0];
        Assert.Equal("Caja y bancos", cash.FunctionLabel);
        Assert.Equal("1.1.01 - Caja", cash.AccountLabel);
        Assert.Equal("Cuenta inactiva o de grupo", cash.StatusLabel);
        Assert.True(cash.NeedsAttention);
        Assert.Equal("Cobros y pagos de contado.", cash.FunctionHelp);
        Assert.True(cash.IsConfigured);
        var revenue = vm.Functions[1];
        Assert.Equal("Sin cuenta asignada", revenue.AccountLabel);
        Assert.Equal("Sin configurar", revenue.StatusLabel);
        Assert.False(revenue.IsConfigured);
        Assert.Equal("0 de 2 funciones listas para contabilizar.", vm.ReadinessLabel);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task El_selector_recorre_todas_las_paginas_y_omite_cuentas_que_no_admiten_movimientos()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            if (req.RequestUri!.AbsolutePath.Contains("posting-accounts", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, Unconfigured);
            }

            return req.RequestUri!.Query.Contains("page=2", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, AccountsPage(
                    Account("33333333-3333-3333-3333-333333333333", "4.1.01", "Ventas"), 101, 2))
                : Json(HttpStatusCode.OK, AccountsPage(
                    Account("22222222-2222-2222-2222-222222222222", "1.1.01", "Caja") + ","
                    + Account("44444444-4444-4444-4444-444444444444", "1.1", "Grupo caja", allowsPosting: false),
                    101));
        });

        await vm.LoadCommand.ExecutionTask!;

        Assert.Contains("/api/v1/accounts?page=1&pageSize=100&isActive=true", urls);
        Assert.Contains("/api/v1/accounts?page=2&pageSize=100&isActive=true", urls);
        Assert.Equal(["1.1.01", "4.1.01"], vm.Selectable.Select(a => a.Code));
    }

    [Fact]
    public async Task Guardar_sin_cuenta_avisa_y_no_llama_a_la_API()
    {
        var methods = new List<HttpMethod>();
        var vm = CreateViewModel(req =>
        {
            methods.Add(req.Method);
            return req.RequestUri!.AbsolutePath.Contains("posting-accounts", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, Unconfigured)
                : Json(HttpStatusCode.OK, AccountsPage(string.Empty, 0));
        });
        await vm.LoadCommand.ExecutionTask!;
        vm.EditCommand.Execute(vm.Functions[0]);
        methods.Clear();

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Seleccione la cuenta del plan.", vm.AccountError);
        Assert.Empty(methods);
        Assert.True(vm.IsEditing);
        Assert.Equal("Cuenta para «Caja y bancos»", vm.FormTitle);
    }

    [Fact]
    public async Task Asignar_envia_el_codigo_a_la_funcion_elegida_y_recarga()
    {
        var sent = new List<(HttpMethod Method, string Path)>();
        var vm = CreateViewModel(req =>
        {
            sent.Add((req.Method, req.RequestUri!.AbsolutePath));
            if (req.Method == HttpMethod.Put)
            {
                return Json(HttpStatusCode.OK, """
                    {"function":"Cash","accountId":"22222222-2222-2222-2222-222222222222","accountCode":"1.1.01",
                     "accountName":"Caja","isActive":true,"allowsPosting":true,"isUsable":true,
                     "updatedAtUtc":"2026-11-28T10:00:00+00:00"}
                    """);
            }

            return req.RequestUri!.AbsolutePath.Contains("posting-accounts", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, Configured("1.1.01", "Caja"))
                : Json(HttpStatusCode.OK, AccountsPage(Account("22222222-2222-2222-2222-222222222222", "1.1.01", "Caja"), 1));
        });
        await vm.LoadCommand.ExecutionTask!;
        vm.EditCommand.Execute(vm.Functions[0]);
        vm.FormAccount = vm.Selectable.Single();

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains((HttpMethod.Put, "/api/v1/accounting/posting-accounts/Cash"), sent);
        Assert.Equal("«Caja y bancos» usará la cuenta 1.1.01.", vm.SuccessMessage);
        Assert.False(vm.IsEditing);
        Assert.Equal("1 de 2 funciones listas para contabilizar.", vm.ReadinessLabel);
    }

    [Fact]
    public async Task Un_rechazo_del_servidor_se_muestra_y_no_declara_exito()
    {
        var vm = CreateViewModel(req =>
        {
            if (req.Method == HttpMethod.Put)
            {
                return Json(HttpStatusCode.UnprocessableEntity, """
                    {"code":"posting_account_not_postable","title":"Regla de negocio",
                     "detail":"La cuenta '1.1' está inactiva o no admite movimientos."}
                    """);
            }

            return req.RequestUri!.AbsolutePath.Contains("posting-accounts", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, Unconfigured)
                : Json(HttpStatusCode.OK, AccountsPage(Account("22222222-2222-2222-2222-222222222222", "1.1", "Grupo"), 1));
        });
        await vm.LoadCommand.ExecutionTask!;
        vm.EditCommand.Execute(vm.Functions[0]);
        vm.FormAccount = vm.Selectable.Single();

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("La cuenta '1.1' está inactiva o no admite movimientos.", vm.ErrorMessage);
        Assert.Null(vm.SuccessMessage);
    }

    [Fact]
    public async Task Quitar_pide_confirmacion_y_avisa_que_los_asientos_no_cambian()
    {
        var sent = new List<(HttpMethod Method, string Path)>();
        var vm = CreateViewModel(req =>
        {
            sent.Add((req.Method, req.RequestUri!.AbsolutePath));
            if (req.Method == HttpMethod.Delete)
            {
                return Json(HttpStatusCode.OK, """
                    {"function":"Cash","accountId":null,"accountCode":null,"accountName":null,"isActive":null,
                     "allowsPosting":null,"isUsable":false,"updatedAtUtc":null}
                    """);
            }

            return req.RequestUri!.AbsolutePath.Contains("posting-accounts", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, Configured("1.1.01", "Caja"))
                : Json(HttpStatusCode.OK, AccountsPage(Account("22222222-2222-2222-2222-222222222222", "1.1.01", "Caja"), 1));
        });
        await vm.LoadCommand.ExecutionTask!;

        // Una función sin configurar no ofrece quitar nada.
        vm.AskRemovalCommand.Execute(vm.Functions[1]);
        Assert.Null(vm.PendingRemoval);

        vm.AskRemovalCommand.Execute(vm.Functions[0]);
        Assert.NotNull(vm.PendingRemoval);
        vm.CancelRemovalCommand.Execute(null);
        Assert.Null(vm.PendingRemoval);
        Assert.DoesNotContain(sent, s => s.Method == HttpMethod.Delete);

        vm.AskRemovalCommand.Execute(vm.Functions[0]);
        await vm.ConfirmRemovalCommand.ExecuteAsync(null);

        Assert.Contains((HttpMethod.Delete, "/api/v1/accounting/posting-accounts/Cash"), sent);
        Assert.Null(vm.PendingRemoval);
        Assert.Contains("no cambian", vm.SuccessMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sin_permiso_de_escritura_no_se_carga_el_selector_ni_se_puede_editar()
    {
        var urls = new List<string>();
        var vm = CreateViewModel(req =>
        {
            urls.Add(req.RequestUri!.AbsolutePath);
            return Json(HttpStatusCode.OK, Configured("1.1.01", "Caja"));
        }, canWrite: false);

        await vm.LoadCommand.ExecutionTask!;
        vm.EditCommand.Execute(vm.Functions[0]);
        vm.AskRemovalCommand.Execute(vm.Functions[0]);

        Assert.False(vm.CanWrite);
        Assert.Equal("/api/v1/accounting/posting-accounts", Assert.Single(urls));
        Assert.Empty(vm.Selectable);
        Assert.False(vm.IsEditing);
        Assert.Null(vm.PendingRemoval);
    }

    private static SessionState Session(bool canWrite)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Empresa ficticia");
        session.SetTenantDetails(
            canWrite
                ? ["accounting.accounts.read", "accounting.posting-map.write"]
                : ["accounting.accounts.read"],
            ["accounting"]);
        return session;
    }

    private static PostingAccountsViewModel CreateViewModel(
        Func<HttpRequestMessage, HttpResponseMessage> responder, bool canWrite = true)
    {
        var api = new ErpApiClient(new HttpClient(new StubHandler(responder)) { BaseAddress = new Uri("https://api.test/") });
        return new PostingAccountsViewModel(new PostingAccountsApi(api), new AccountingApi(api), Session(canWrite));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
