using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;

namespace ERP.UnitTests.Frontend;

public sealed partial class GeneralLedgerAndStatementsFrontendTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web)
    {
        IgnoreReadOnlyProperties = true,
    };

    [Theory]
    [InlineData("purchases", "receipt")]
    [InlineData("accounting", "reversal")]
    [InlineData("accounting", "partial-reversal")]
    [InlineData("inventory", "adjustment")]
    public async Task Consultar_origen_abre_compra_o_asiento_original_y_conserva_otras_referencias(string module, string type)
    {
        var urls = new List<string>();
        var vm = CreateLedgerViewModel(req =>
        {
            urls.Add(req.RequestUri!.AbsolutePath);
            return req.RequestUri.AbsolutePath switch
            {
                "/api/v1/accounting/ledger" => Json(HttpStatusCode.OK, LedgerJson("1.1", "Caja", AccountCashId)),
                var path when path == $"/api/v1/purchases/{PurchaseDocId:D}" => Json(HttpStatusCode.OK,
                    JsonSerializer.Serialize(new SourcePurchaseSummary(PurchaseDocId, "C-001", "Proveedor Andino",
                        new DateOnly(2026, 2, 10), "Confirmed", 115m), WebJson)),
                var path when path == $"/api/v1/journal-entries/{PurchaseDocId:D}" => Json(HttpStatusCode.OK,
                    JsonSerializer.Serialize(SourceEntry("purchases", "receipt") with
                    {
                        Id = PurchaseDocId,
                        Description = "Compra original de materiales",
                    }, WebJson)),
                _ => Json(HttpStatusCode.NotFound, "{}"),
            };
        }, initialAccountId: AccountCashId,
        permissions: ["accounting.entries.read", "purchases.documents.read"]);
        await vm.InitializeCommand.ExecutionTask!;
        vm.SelectedEntry = SourceEntry(module, type);
        var requestsBefore = urls.Count;

        await vm.InspectSourceCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.HasSourceDetail);
        if (module == "purchases")
        {
            Assert.Equal("Compra C-001", vm.SourceDetailTitle);
            Assert.Contains("Proveedor Andino", vm.SourceDetailBody!);
            Assert.Contains(PurchaseDocId.ToString("D"), vm.SourceDetailBody!);
            Assert.Equal($"/api/v1/purchases/{PurchaseDocId:D}", urls[^1]);
        }
        else if (module == "accounting")
        {
            Assert.Contains("Asiento original", vm.SourceDetailTitle!);
            Assert.Contains("Compra original de materiales", vm.SourceDetailBody!);
            Assert.Equal($"/api/v1/journal-entries/{PurchaseDocId:D}", urls[^1]);
        }
        else
        {
            Assert.Equal(requestsBefore, urls.Count);
            Assert.Contains(PurchaseDocId.ToString("D"), vm.SourceDetailBody!);
        }

        vm.CloseDetailCommand.Execute(null);
        Assert.False(vm.HasSelectedEntry);
        Assert.False(vm.HasSourceDetail);
        Assert.Null(vm.SourceDetailBody);
    }

    [Theory]
    [InlineData("sales", "sale", "sales.invoices.read")]
    [InlineData("purchases", "receipt", "purchases.documents.read")]
    public async Task Sin_permiso_comercial_se_muestra_referencia_sin_consultar_el_modulo(string module, string type, string permission)
    {
        var requests = 0;
        var vm = CreateLedgerViewModel(_ =>
        {
            requests++;
            return Json(HttpStatusCode.OK, LedgerJson("1.1", "Caja", AccountCashId));
        }, initialAccountId: AccountCashId, permissions: ["accounting.entries.read"]);
        await vm.InitializeCommand.ExecutionTask!;
        vm.SelectedEntry = SourceEntry(module, type);
        var requestsBefore = requests;

        await vm.InspectSourceCommand.ExecuteAsync(null);

        Assert.Equal(requestsBefore, requests);
        Assert.Contains(permission, vm.SourceDetailBody!);
        Assert.Contains(PurchaseDocId.ToString("D"), vm.SourceDetailBody!);
        Assert.True(vm.HasSourceDetail);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task El_mayor_pagina_sin_reiniciar_saldos_y_recupera_una_pagina_que_desaparecio()
    {
        var urls = new List<string>();
        var vm = CreateLedgerViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            var page = req.RequestUri.Query.Contains("page=3&", StringComparison.Ordinal) ? 3
                : req.RequestUri.Query.Contains("page=2&", StringComparison.Ordinal) ? 2 : 1;
            return Json(HttpStatusCode.OK, LedgerPageJson(page));
        }, initialAccountId: AccountCashId, permissions: ["accounting.entries.read"]);
        await vm.InitializeCommand.ExecutionTask!;
        Assert.False(vm.CanGoPrevious);
        Assert.True(vm.CanGoNext);
        Assert.Equal(20, vm.Movements.Count);

        var requests = urls.Count;
        await vm.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(requests, urls.Count);
        await vm.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Page);
        Assert.False(vm.CanGoNext);
        Assert.Equal(121m, Assert.Single(vm.Movements).RunningBalance);
        Assert.Equal(121m, vm.Report!.ClosingBalance);
        Assert.Contains("21 movimiento(s)", vm.PageLabel);

        requests = urls.Count;
        await vm.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(requests, urls.Count);
        await vm.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Page);
        Assert.Equal(101m, vm.Movements[0].RunningBalance);

        // Una recarga sobre una página ya inexistente vuelve a la última disponible.
        vm.Page = 3;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Page);
        Assert.Contains("page=3&", urls[^2]);
        Assert.Contains("page=2&", urls[^1]);
        Assert.Equal(121m, Assert.Single(vm.Movements).RunningBalance);

        requests = urls.Count;
        vm.From = null;
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.NotNull(vm.FilterError);
        Assert.Equal(requests, urls.Count);
        vm.From = new DateTime(2026, 4, 1);
        vm.To = new DateTime(2026, 3, 1);
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.Contains("posterior", vm.FilterError!);
        Assert.Equal(requests, urls.Count);

        await vm.ClearFiltersCommand.ExecuteAsync(null);
        Assert.Null(vm.FilterError);
        Assert.Equal(1, vm.Page);
        Assert.Contains("from=2026-02-01&to=2026-02-28", urls[^1]);
    }

    [Fact]
    public async Task El_mayor_conserva_el_informe_ante_error_y_puede_reintentar_una_consulta_vacia()
    {
        var fail = false;
        var vm = CreateLedgerViewModel(_ => fail
            ? Json(HttpStatusCode.ServiceUnavailable, """{"detail":"Consulta temporalmente indisponible"}""")
            : Json(HttpStatusCode.OK, LedgerJson("1.1", "Caja", AccountCashId)),
            initialAccountId: AccountCashId, permissions: ["accounting.entries.read"]);
        await vm.InitializeCommand.ExecutionTask!;
        var report = vm.Report;
        fail = true;

        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Same(report, vm.Report);
        Assert.NotNull(vm.ErrorMessage);
        Assert.False(vm.HasNoMovements);

        fail = false;
        await vm.ActiveRetryCommand.ExecuteAsync(null);
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.HasNoMovements);
        Assert.Equal(50m, vm.Report!.ClosingBalance);
    }

    [Fact]
    public async Task Resultados_valida_fechas_preserva_el_informe_ante_error_y_restablece_la_consulta()
    {
        var urls = new List<string>();
        var fail = false;
        var api = CreateClient(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return fail ? Json(HttpStatusCode.ServiceUnavailable, """{"detail":"Error temporal"}""")
                : Json(HttpStatusCode.OK, JsonSerializer.Serialize(new IncomeStatementItem(
                    new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28),
                    [StatementLine(AccountIncomeId, "Income", 100m)],
                    [StatementLine(AccountCashId, "Expense", 175m)],
                    100m, 175m, -75m, false, true), WebJson));
        });
        var vm = new IncomeStatementViewModel(new FinancialStatementsApi(api),
            time: new FakeTimeProvider(new DateTimeOffset(2026, 2, 18, 12, 0, 0, TimeSpan.Zero)));
        await vm.LoadCommand.ExecutionTask!;
        Assert.Equal("Pérdida del período", vm.Statement!.ResultTitle);
        Assert.Equal(-75m, vm.Statement.NetIncome);
        Assert.Equal(175m, Assert.Single(vm.ExpenseLines).Amount);
        Assert.False(vm.IsEmpty);

        var requests = urls.Count;
        vm.To = null;
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.NotNull(vm.FilterError);
        Assert.Equal(requests, urls.Count);
        vm.From = new DateTime(2026, 3, 1);
        vm.To = new DateTime(2026, 2, 1);
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.Contains("posterior", vm.FilterError!);
        Assert.Equal(requests, urls.Count);

        var previous = vm.Statement;
        fail = true;
        vm.From = new DateTime(2026, 1, 1);
        await vm.FilterCommand.ExecuteAsync(null);
        Assert.Same(previous, vm.Statement);
        Assert.NotNull(vm.ErrorMessage);
        fail = false;
        await vm.ClearFiltersCommand.ExecuteAsync(null);
        Assert.Null(vm.FilterError);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal("/api/v1/accounting/statements/income-statement?from=2026-02-01&to=2026-02-28", urls[^1]);
    }

    [Fact]
    public async Task Situacion_financiera_muestra_diferencias_y_preserva_el_informe_hasta_una_recarga_correcta()
    {
        var urls = new List<string>();
        var fail = false;
        var empty = false;
        var api = CreateClient(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            var report = empty
                ? new BalanceSheetItem(new DateOnly(2026, 2, 18), [], [], [], 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, true)
                : new BalanceSheetItem(new DateOnly(2026, 2, 18),
                    [StatementLine(AccountCashId, "Asset", 100m)],
                    [StatementLine(Guid.NewGuid(), "Liability", 40m)],
                    [StatementLine(Guid.NewGuid(), "Equity", 50m)],
                    100m, 40m, 50m, 0m, 0m, 50m, 90m, 10m, false);
            return fail ? Json(HttpStatusCode.ServiceUnavailable, """{"detail":"Error temporal"}""")
                : Json(HttpStatusCode.OK, JsonSerializer.Serialize(report, WebJson));
        });
        var vm = new BalanceSheetViewModel(new FinancialStatementsApi(api),
            time: new FakeTimeProvider(new DateTimeOffset(2026, 2, 18, 12, 0, 0, TimeSpan.Zero)));
        await vm.LoadCommand.ExecutionTask!;
        Assert.Contains("Diferencia detectada", vm.EquationLabel);
        Assert.Equal(40m, Assert.Single(vm.LiabilityLines).Amount);
        Assert.Equal(50m, Assert.Single(vm.EquityLines).Amount);
        Assert.False(vm.IsEmpty);

        var requests = urls.Count;
        vm.AsOfDate = null;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.NotNull(vm.FilterError);
        Assert.Equal(requests, urls.Count);
        var previous = vm.Statement;
        vm.AsOfDate = new DateTime(2025, 12, 31);
        fail = true;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Same(previous, vm.Statement);
        Assert.NotNull(vm.ErrorMessage);

        fail = false;
        empty = true;
        await vm.ClearFiltersCommand.ExecuteAsync(null);
        Assert.Equal("/api/v1/accounting/statements/balance-sheet?asOf=2026-02-18", urls[^1]);
        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.FilterError);
        Assert.Empty(vm.AssetLines);
        Assert.Empty(vm.LiabilityLines);
        Assert.Empty(vm.EquityLines);
        Assert.True(vm.IsEmpty);
        Assert.Contains("cuadrada", vm.EquationLabel);
    }

    private static JournalEntryItem SourceEntry(string module, string type) => new(
        PurchaseEntryId, new DateOnly(2026, 2, 10), "Documento seleccionado", "Posted",
        module, type, PurchaseDocId, DateTimeOffset.Parse("2026-02-10T15:00:00Z", CultureInfo.InvariantCulture),
        115m, 115m, []);

    private static FinancialStatementLineItem StatementLine(Guid id, string kind, decimal amount) =>
        new(id, "1.1", "Cuenta del informe", kind, kind == "Expense" || kind == "Asset" ? "Debit" : "Credit",
            true, kind == "Expense" || kind == "Asset" ? amount : 0m,
            kind == "Expense" || kind == "Asset" ? 0m : amount, amount, false);

    private static string LedgerPageJson(int page)
    {
        var payload = JsonNode.Parse(LedgerJson("1.1", "Caja", AccountCashId))!;
        payload["openingDebit"] = 100m;
        payload["openingBalance"] = 100m;
        payload["periodDebit"] = 21m;
        payload["closingDebit"] = 121m;
        payload["closingBalance"] = 121m;
        payload["movements"]!["page"] = page;
        payload["movements"]!["totalCount"] = 21;
        var indices = page == 1 ? Enumerable.Range(1, 20) : page == 2 ? [21] : Enumerable.Empty<int>();
        var movements = indices.Select(index => new GeneralLedgerMovementItem(
            Guid.NewGuid(), new DateOnly(2026, 2, index), DateTimeOffset.Parse("2026-02-10T15:00:00Z", CultureInfo.InvariantCulture),
            "Movimiento " + index, "Posted", "accounting", "manual", Guid.NewGuid(), 1,
            1m, 0m, null, 100m + index)).ToArray();
        payload["movements"]!["items"] = JsonSerializer.SerializeToNode(movements, WebJson);
        return payload.ToJsonString();
    }
}
