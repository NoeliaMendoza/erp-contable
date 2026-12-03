using System.Net;
using System.Text;
using ERP.Frontend;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;

namespace ERP.UnitTests.Frontend;

/// <summary>
/// Pantallas «Libro mayor», «Estado de resultados» y «Estado de situación financiera» (#55), además de la
/// navegación desde los saldos al mayor, al detalle del asiento y al documento de origen.
/// </summary>
public sealed partial class GeneralLedgerAndStatementsFrontendTests
{
    private static readonly Guid AccountCashId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AccountIncomeId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SaleEntryId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid SaleDocId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid PurchaseEntryId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid PurchaseDocId = Guid.Parse("66666666-6666-6666-6666-666666666666");

    [Fact]
    public async Task El_mayor_carga_cuentas_inactivas_pagina_movimientos_y_navega_a_detalle_y_venta_origen()
    {
        var urls = new List<string>();
        var vm = CreateLedgerViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            if (req.RequestUri!.AbsolutePath.StartsWith("/api/v1/accounts", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, $$"""
                    {
                      "items":[
                        {"id":"{{AccountCashId:D}}","code":"1.1.01","name":"Caja","kind":"Asset","normalBalance":"Debit","parentId":null,"allowsPosting":true,"isActive":false}
                      ],
                      "totalCount":1,"page":1,"pageSize":100
                    }
                    """);
            }

            if (req.RequestUri!.AbsolutePath.StartsWith("/api/v1/accounting/ledger", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, $$"""
                    {
                      "accountId":"{{AccountCashId:D}}",
                      "code":"1.1.01",
                      "name":"Caja",
                      "kind":"Asset",
                      "normalBalance":"Debit",
                      "allowsPosting":true,
                      "isActive":false,
                      "from":"2026-02-01",
                      "to":"2026-02-28",
                      "openingDebit":100.00,
                      "openingCredit":0.00,
                      "openingBalance":100.00,
                      "periodDebit":50.00,
                      "periodCredit":20.00,
                      "closingDebit":150.00,
                      "closingCredit":20.00,
                      "closingBalance":130.00,
                      "movements":{
                        "items":[
                          {
                            "journalEntryId":"{{SaleEntryId:D}}",
                            "accountingDate":"2026-02-10",
                            "postedAtUtc":"2026-02-10T15:00:00+00:00",
                            "description":"Venta POS-001",
                            "status":"Posted",
                            "sourceModule":"sales",
                            "sourceDocumentType":"sale",
                            "sourceDocumentId":"{{SaleDocId:D}}",
                            "lineNumber":1,
                            "debit":50.00,
                            "credit":0.00,
                            "memo":"Cobro",
                            "runningBalance":150.00
                          },
                          {
                            "journalEntryId":"{{PurchaseEntryId:D}}",
                            "accountingDate":"2026-02-12",
                            "postedAtUtc":"2026-02-12T15:00:00+00:00",
                            "description":"Compra COM-001",
                            "status":"Posted",
                            "sourceModule":"purchases",
                            "sourceDocumentType":"receipt",
                            "sourceDocumentId":"{{PurchaseDocId:D}}",
                            "lineNumber":2,
                            "debit":0.00,
                            "credit":20.00,
                            "memo":"Pago",
                            "runningBalance":130.00
                          }
                        ],
                        "totalCount":25,
                        "page":1,
                        "pageSize":20
                      }
                    }
                    """);
            }

            if (req.RequestUri!.AbsolutePath == $"/api/v1/journal-entries/{SaleEntryId:D}")
            {
                return Json(HttpStatusCode.OK, $$"""
                    {
                      "id":"{{SaleEntryId:D}}","accountingDate":"2026-02-10","description":"Venta POS-001",
                      "status":"Posted","sourceModule":"sales","sourceDocumentType":"sale",
                      "sourceDocumentId":"{{SaleDocId:D}}","postedAtUtc":"2026-02-10T15:00:00+00:00",
                      "totalDebit":50.00,"totalCredit":50.00,
                      "lines":[
                        {"lineNumber":1,"accountId":"{{AccountCashId:D}}","accountCode":"1.1.01","accountName":"Caja","debit":50.00,"credit":0,"memo":"Cobro"},
                        {"lineNumber":2,"accountId":"{{AccountIncomeId:D}}","accountCode":"4.1.01","accountName":"Ventas","debit":0,"credit":50.00,"memo":null}
                      ]
                    }
                    """);
            }

            if (req.RequestUri!.AbsolutePath == $"/api/v1/sales/{SaleDocId:D}")
            {
                return Json(HttpStatusCode.OK, $$"""
                    {
                      "id":"{{SaleDocId:D}}","number":"VTA-0001","customerName":"Cliente Demo",
                      "customerId":null,"saleDate":"2026-02-10","status":"Confirmed",
                      "subtotal":50.00,"taxTotal":0.00,"total":50.00,"electronicStatus":"NotRequested",
                      "stockMovementId":null,"journalEntryId":"{{SaleEntryId:D}}","lines":[]
                    }
                    """);
            }

            return Json(HttpStatusCode.NotFound, "{}");
        }, initialAccountId: AccountCashId, from: new DateOnly(2026, 2, 1), to: new DateOnly(2026, 2, 28));

        await vm.InitializeCommand.ExecutionTask!;

        // Carga plan sin filtrar isActive para conservar cuentas inactivas con histórico.
        Assert.Contains("/api/v1/accounts?page=1&pageSize=100", urls);
        Assert.Contains($"/api/v1/accounting/ledger?accountId={AccountCashId:D}&from=2026-02-01&to=2026-02-28&page=1&pageSize=20", urls);
        Assert.Equal("1.1.01 - Caja [Inactiva]", vm.Report!.AccountHeader);
        Assert.Equal(2, vm.Movements.Count);
        Assert.True(vm.CanGoNext);
        Assert.Equal("Página 1 de 2 · 25 movimiento(s)", vm.PageLabel);

        // Detalle del asiento + navegación al documento origen de Ventas.
        await vm.InspectEntryCommand.ExecuteAsync(vm.Movements[0]);
        Assert.True(vm.HasSelectedEntry);
        Assert.Equal("Venta POS-001", vm.SelectedEntry!.Description);

        await vm.InspectSourceCommand.ExecuteAsync(null);
        Assert.True(vm.HasSourceDetail);
        Assert.Equal("Venta VTA-0001", vm.SourceDetailTitle);
        Assert.Contains("Cliente Demo", vm.SourceDetailBody!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Estado_de_resultados_y_situacion_financiera_navegan_al_mayor_y_usan_hora_Ecuador()
    {
        var ledgerNavigations = new List<(Guid AccountId, DateOnly From, DateOnly To)>();
        var incomeNavigations = new List<(DateOnly From, DateOnly To)>();
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-01T01:00:00Z")); // 2026-11-30 en Guayaquil

        var incomeUrls = new List<string>();
        var apiIncome = CreateClient(req =>
        {
            incomeUrls.Add(req.RequestUri!.PathAndQuery);
            return Json(HttpStatusCode.OK, $$"""
                {
                  "from":"2026-11-01","to":"2026-11-30",
                  "incomeLines":[
                    {"accountId":"{{AccountIncomeId:D}}","code":"4.1.01","name":"Ventas","kind":"Income","normalBalance":"Credit","isActive":true,"debit":0,"credit":500,"amount":500,"isContraNature":false}
                  ],
                  "expenseLines":[],
                  "totalIncome":500,"totalExpenses":0,"netIncome":500,"isProfit":true,"isLoss":false
                }
                """);
        });

        var incomeVm = new IncomeStatementViewModel(
            new FinancialStatementsApi(apiIncome),
            (id, from, to) => ledgerNavigations.Add((id, from, to)),
            time: clock);
        await incomeVm.LoadCommand.ExecutionTask!;

        Assert.Equal("/api/v1/accounting/statements/income-statement?from=2026-11-01&to=2026-11-30", Assert.Single(incomeUrls));
        incomeVm.OpenLedgerCommand.Execute(incomeVm.IncomeLines[0]);
        Assert.Equal((AccountIncomeId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)), Assert.Single(ledgerNavigations));

        ledgerNavigations.Clear();
        var balanceUrls = new List<string>();
        var apiBalance = CreateClient(req =>
        {
            balanceUrls.Add(req.RequestUri!.PathAndQuery);
            return Json(HttpStatusCode.OK, $$"""
                {
                  "asOfDate":"2026-11-30",
                  "assetLines":[
                    {"accountId":"{{AccountCashId:D}}","code":"1.1.01","name":"Caja","kind":"Asset","normalBalance":"Debit","isActive":true,"debit":500,"credit":0,"amount":500,"isContraNature":false}
                  ],
                  "liabilityLines":[],
                  "equityLines":[],
                  "totalAssets":500,"totalLiabilities":0,"equityAccountsTotal":0,
                  "priorPeriodsNetResult":0,"currentPeriodNetResult":500,"totalEquity":500,
                  "totalLiabilitiesAndEquity":500,"difference":0,"isBalanced":true
                }
                """);
        });

        var balanceVm = new BalanceSheetViewModel(
            new FinancialStatementsApi(apiBalance),
            (id, from, to) => ledgerNavigations.Add((id, from, to)),
            (from, to) => incomeNavigations.Add((from, to)),
            time: clock);
        await balanceVm.LoadCommand.ExecutionTask!;

        Assert.Equal("/api/v1/accounting/statements/balance-sheet?asOf=2026-11-30", Assert.Single(balanceUrls));
        balanceVm.OpenLedgerCommand.Execute(balanceVm.AssetLines[0]);
        Assert.Equal((AccountCashId, new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 30)), Assert.Single(ledgerNavigations));

        balanceVm.OpenCurrentIncomeStatementCommand.Execute(null);
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 30)), Assert.Single(incomeNavigations));
    }

    [Fact]
    public async Task Con_solo_entries_read_y_sin_initialAccountId_carga_selector_desde_balance_y_consulta_mayor()
    {
        var urls = new List<string>();
        var vm = CreateLedgerViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            if (req.RequestUri!.AbsolutePath == "/api/v1/accounting/trial-balance")
            {
                return Json(HttpStatusCode.OK, TrialBalanceJson());
            }

            if (req.RequestUri!.AbsolutePath == "/api/v1/accounting/ledger")
            {
                return Json(HttpStatusCode.OK, LedgerJson("1.1.01", "Caja", AccountCashId));
            }

            return Json(HttpStatusCode.Forbidden, "{}");
        },
        permissions: ["accounting.entries.read"],
        useTrialBalanceFallback: true);

        await vm.InitializeCommand.ExecutionTask!;

        Assert.DoesNotContain(urls, u => u.StartsWith("/api/v1/accounts", StringComparison.Ordinal));
        Assert.Contains("/api/v1/accounting/trial-balance?from=2026-02-01&to=2026-02-28&includeZero=true", urls);
        Assert.Contains($"/api/v1/accounting/ledger?accountId={AccountCashId:D}&from=2026-02-01&to=2026-02-28&page=1&pageSize=20", urls);
        Assert.True(vm.HasAccountSelector);
        Assert.Single(vm.SelectableAccounts);
        Assert.Equal("1.1.01 - Caja", vm.Report!.AccountHeader);
    }

    [Fact]
    public async Task Con_solo_entries_read_y_con_initialAccountId_abre_el_mayor_directamente_sin_tocar_accounts()
    {
        var urls = new List<string>();
        var vm = CreateLedgerViewModel(req =>
        {
            urls.Add(req.RequestUri!.PathAndQuery);
            return req.RequestUri!.AbsolutePath == "/api/v1/accounting/ledger"
                ? Json(HttpStatusCode.OK, LedgerJson("4.1.01", "Ventas", AccountIncomeId))
                : Json(HttpStatusCode.Forbidden, "{}");
        },
        initialAccountId: AccountIncomeId,
        from: new DateOnly(2026, 5, 1),
        to: new DateOnly(2026, 5, 31),
        permissions: ["accounting.entries.read"]);

        await vm.InitializeCommand.ExecutionTask!;

        Assert.Equal(
            [$"/api/v1/accounting/ledger?accountId={AccountIncomeId:D}&from=2026-05-01&to=2026-05-31&page=1&pageSize=20"],
            urls);
        Assert.Equal("4.1.01 - Ventas", vm.Report!.AccountHeader);
    }

    [Fact]
    public async Task Si_falla_la_carga_inicial_del_selector_ActiveRetryCommand_vuelve_a_cargar_las_cuentas()
    {
        var accountAttempts = 0;
        var vm = CreateLedgerViewModel(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/v1/accounts")
            {
                accountAttempts++;
                if (accountAttempts == 1)
                {
                    return Json(HttpStatusCode.InternalServerError, """{"detail":"Fallo temporal al cargar cuentas"}""");
                }

                return Json(HttpStatusCode.OK, $$"""
                    {
                      "items":[
                        {"id":"{{AccountCashId:D}}","code":"1.1.01","name":"Caja","kind":"Asset","normalBalance":"Debit","parentId":null,"allowsPosting":true,"isActive":true}
                      ],
                      "totalCount":1,"page":1,"pageSize":100
                    }
                    """);
            }

            return Json(HttpStatusCode.OK, LedgerJson("1.1.01", "Caja", AccountCashId));
        });

        await vm.InitializeCommand.ExecutionTask!;

        Assert.True(vm.SelectorLoadFailed);
        Assert.Empty(vm.SelectableAccounts);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Same(vm.LoadAccountsCommand, vm.ActiveRetryCommand);

        await vm.ActiveRetryCommand.ExecuteAsync(null);

        Assert.False(vm.SelectorLoadFailed);
        Assert.Null(vm.ErrorMessage);
        Assert.Single(vm.SelectableAccounts);
        Assert.Equal(AccountCashId, vm.SelectedAccount!.Id);
        Assert.Same(vm.LoadCommand, vm.ActiveRetryCommand);
    }

    [Fact]
    public async Task PageFactory_conserva_la_pantalla_origen_y_su_estado_al_volver_desde_mayor_y_resultados()
    {
        ViewModelBase? currentPage = null;
        var api = CreateClient(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            return path switch
            {
                "/api/v1/accounting/trial-balance" => Json(HttpStatusCode.OK, TrialBalanceJson()),
                "/api/v1/accounting/statements/balance-sheet" => Json(HttpStatusCode.OK, $$"""
                    {
                      "asOfDate":"2025-07-15",
                      "assetLines":[{"accountId":"{{AccountCashId:D}}","code":"1.1.01","name":"Caja","kind":"Asset","normalBalance":"Debit","isActive":true,"debit":250,"credit":0,"amount":250,"isContraNature":false}],
                      "liabilityLines":[],"equityLines":[],
                      "totalAssets":250,"totalLiabilities":0,"equityAccountsTotal":0,
                      "priorPeriodsNetResult":0,"currentPeriodNetResult":250,"totalEquity":250,
                      "totalLiabilitiesAndEquity":250,"difference":0,"isBalanced":true
                    }
                    """),
                "/api/v1/accounting/statements/income-statement" => Json(HttpStatusCode.OK, $$"""
                    {
                      "from":"2025-04-01","to":"2025-07-15",
                      "incomeLines":[{"accountId":"{{AccountIncomeId:D}}","code":"4.1.01","name":"Ventas","kind":"Income","normalBalance":"Credit","isActive":true,"debit":0,"credit":250,"amount":250,"isContraNature":false}],
                      "expenseLines":[],"totalIncome":250,"totalExpenses":0,"netIncome":250,"isProfit":true,"isLoss":false
                    }
                    """),
                "/api/v1/accounting/ledger" => Json(HttpStatusCode.OK, LedgerJson("1.1.01", "Caja", AccountCashId)),
                _ => Json(HttpStatusCode.OK, """{"items":[],"totalCount":0,"page":1,"pageSize":100}"""),
            };
        });

        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Empresa ficticia");
        session.SetTenantDetails(["accounting.entries.read", "accounting.accounts.read"], ["accounting"]);

        var factory = new PageFactory(api, session, new FrontendSettings(new Uri("https://api.test/")), new StubAuth())
        {
            OpenShellPage = page => currentPage = page,
        };

        // Flujo 1: Balance (fechas y filtros personalizados) -> Mayor -> Volver.
        var trialVm = factory.AccountingTrialBalance();
        await trialVm.LoadCommand.ExecutionTask!;
        trialVm.From = new DateTime(2025, 3, 1);
        trialVm.To = new DateTime(2025, 3, 31);
        trialVm.AccountFilter = "Caja";
        trialVm.IncludeZeroAccounts = true;
        await trialVm.FilterCommand.ExecuteAsync(null);

        trialVm.OpenLedgerCommand.Execute(trialVm.Lines[0]);
        var ledgerFromTrial = Assert.IsType<GeneralLedgerViewModel>(currentPage);
        await ledgerFromTrial.InitializeCommand.ExecutionTask!;
        ledgerFromTrial.GoBackCommand.Execute(null);

        Assert.Same(trialVm, currentPage);
        Assert.Equal(new DateTime(2025, 3, 1), trialVm.From);
        Assert.Equal(new DateTime(2025, 3, 31), trialVm.To);
        Assert.Equal("Caja", trialVm.AccountFilter);
        Assert.True(trialVm.IncludeZeroAccounts);

        // Flujo 2: Situación financiera -> Estado de resultados (fechas editadas) -> Mayor -> Volver -> Volver.
        var balanceVm = factory.AccountingBalanceSheet();
        await balanceVm.LoadCommand.ExecutionTask!;
        balanceVm.AsOfDate = new DateTime(2025, 7, 15);
        await balanceVm.LoadCommand.ExecuteAsync(null);

        balanceVm.OpenCurrentIncomeStatementCommand.Execute(null);
        var incomeVm = Assert.IsType<IncomeStatementViewModel>(currentPage);
        await incomeVm.LoadCommand.ExecutionTask!;
        incomeVm.From = new DateTime(2025, 4, 1);
        incomeVm.To = new DateTime(2025, 7, 15);
        await incomeVm.FilterCommand.ExecuteAsync(null);

        incomeVm.OpenLedgerCommand.Execute(incomeVm.IncomeLines[0]);
        var ledgerFromIncome = Assert.IsType<GeneralLedgerViewModel>(currentPage);
        await ledgerFromIncome.InitializeCommand.ExecutionTask!;

        ledgerFromIncome.GoBackCommand.Execute(null);
        Assert.Same(incomeVm, currentPage);
        Assert.Equal(new DateTime(2025, 4, 1), incomeVm.From);
        Assert.Equal(new DateTime(2025, 7, 15), incomeVm.To);

        incomeVm.GoBackCommand.Execute(null);
        Assert.Same(balanceVm, currentPage);
        Assert.Equal(new DateTime(2025, 7, 15), balanceVm.AsOfDate);
    }

    private static string TrialBalanceJson() => $$"""
        {
          "from":"2026-02-01","to":"2026-02-28","accountFilter":null,"includeZeroAccounts":true,
          "items":[
            {"accountId":"{{AccountCashId:D}}","code":"1.1.01","name":"Caja","kind":"Asset","normalBalance":"Debit","allowsPosting":true,"isActive":true,
             "openingDebit":0,"openingCredit":0,"openingDebtorBalance":0,"openingCreditorBalance":0,
             "periodDebit":50,"periodCredit":0,"closingDebit":50,"closingCredit":0,"closingDebtorBalance":50,"closingCreditorBalance":0,"naturalClosingBalance":50}
          ],
          "totals":{"openingDebit":0,"openingCredit":0,"openingDebtorBalance":0,"openingCreditorBalance":0,"periodDebit":50,"periodCredit":0,"closingDebit":50,"closingCredit":0,"closingDebtorBalance":50,"closingCreditorBalance":0},
          "reconciliation":{"entriesBeforeFromCount":0,"entriesInPeriodCount":1,"totalEntriesUpToToCount":1,"ledgerTotals":{"openingDebit":0,"openingCredit":0,"openingDebtorBalance":0,"openingCreditorBalance":0,"periodDebit":50,"periodCredit":0,"closingDebit":50,"closingCredit":0,"closingDebtorBalance":50,"closingCreditorBalance":0},"isBalanced":true}
        }
        """;

    private static string LedgerJson(string code, string name, Guid accountId) => $$"""
        {
          "accountId":"{{accountId:D}}","code":"{{code}}","name":"{{name}}","kind":"Asset","normalBalance":"Debit",
          "allowsPosting":true,"isActive":true,"from":"2026-02-01","to":"2026-02-28",
          "openingDebit":0,"openingCredit":0,"openingBalance":0,"periodDebit":50,"periodCredit":0,"closingDebit":50,"closingCredit":0,"closingBalance":50,
          "movements":{"items":[],"totalCount":0,"page":1,"pageSize":20}
        }
        """;

    private static GeneralLedgerViewModel CreateLedgerViewModel(
        Func<HttpRequestMessage, HttpResponseMessage> responder,
        Guid? initialAccountId = null,
        DateOnly? from = null,
        DateOnly? to = null,
        string[]? permissions = null,
        bool useTrialBalanceFallback = false)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Empresa ficticia");
        session.SetTenantDetails(
            permissions ?? ["accounting.entries.read", "accounting.accounts.read", "sales.invoices.read", "purchases.documents.read"],
            ["accounting", "sales", "purchases"]);

        var api = CreateClient(responder);
        return new GeneralLedgerViewModel(
            new GeneralLedgerApi(api),
            new JournalApi(api),
            new AccountingApi(api),
            session,
            initialAccountId,
            from,
            to,
            () => { },
            new FakeTimeProvider(new DateTimeOffset(2026, 2, 18, 12, 0, 0, TimeSpan.Zero)),
            useTrialBalanceFallback ? new TrialBalanceApi(api) : null);
    }

    private sealed class StubAuth : IAuthenticationService
    {
        public bool IsAuthenticated => true;
        public event EventHandler<SessionEndedEventArgs>? SessionEnded { add { } remove { } }
        public Task<SignInResult> SignInAsync(CancellationToken cancellationToken) => Task.FromResult(SignInResult.Success);
        public Task SignOutAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static ErpApiClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        new(new HttpClient(new StubHandler(responder)) { BaseAddress = new Uri("https://api.test/") });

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
