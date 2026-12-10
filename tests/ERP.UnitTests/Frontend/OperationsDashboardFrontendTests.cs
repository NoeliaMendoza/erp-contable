using System.Net;
using System.Text;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Modules.Purchases.ViewModels;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;

namespace ERP.UnitTests.Frontend;

public sealed class OperationsDashboardFrontendTests
{
    internal static readonly Guid TenantId = Guid.Parse("0195a000-0000-7000-8000-00000000a001");
    private static readonly Guid SaleId = Guid.Parse("0195a000-0000-7000-8000-00000000d101");
    private static readonly Guid WarehouseId = Guid.Parse("0195a000-0000-7000-8000-00000000d102");

    private static readonly string[] AllFeatures = ["inventory", "sales", "purchases", "accounting", "reporting"];

    private static readonly string[] FullPermissions =
    [
        "platform.branches.read",
        "platform.taxpayers.read",
        "sales.invoices.read",
        "sales.receivables.read",
        "purchases.documents.read",
        "inventory.kardex.read",
    ];

    [Fact]
    public async Task Inicio_distingue_resultados_del_periodo_ordena_pendientes_por_importancia_y_conserva_identificador_completo()
    {
        var shell = CreateShell(RespondHealthy);
        var dashboard = shell.Dashboard;

        await dashboard.ReloadForTestAsync();

        Assert.Equal("Comercial Andina Demo S.A.", dashboard.TenantName);
        Assert.Equal("RUC 1790012345001, 1 sucursal, 1 punto de emisión", dashboard.CompanySubtitle);
        Assert.Equal("USD 175,56", dashboard.SalesTotal);
        Assert.Equal("USD 152,66", dashboard.SalesSubtotal);
        Assert.Equal("USD 22,90", dashboard.SalesTaxTotal);
        Assert.Equal("2 ventas confirmadas", dashboard.SalesCount);

        var recentSale = dashboard.SalesRows[0];
        Assert.Equal("V-0195a0000000700080000000d101", recentSale.Number);

        // Facturas vencidas está en 0 (baja al final con menor peso); Cuentas por pagar (2) precede a Existencias bajo mínimo (1).
        Assert.Equal(
            ["Cuentas por pagar", "Existencias bajo mínimo", "Facturas vencidas"],
            dashboard.PendingItems.Select(item => item.Name).ToArray());
        Assert.Equal(
            ["Ver cuentas por pagar", "Ver productos bajo mínimo", "Ver facturas vencidas"],
            dashboard.PendingItems.Select(item => item.Action).ToArray());

        Assert.True(dashboard.PendingItems[0].RequiresAttention);
        Assert.Contains("USD 288,15", dashboard.PendingItems[0].Context, StringComparison.Ordinal);
        Assert.True(dashboard.PendingItems[1].RequiresAttention);
        Assert.Contains("Bodega Principal", dashboard.PendingItems[1].Context, StringComparison.Ordinal);
        Assert.True(dashboard.PendingItems[2].IsClear);
        Assert.False(dashboard.PendingItems[2].RequiresAttention);
        Assert.True(dashboard.HasAttentionPending);
        Assert.Equal("3 pendientes activos", dashboard.PendingSummaryLabel);
    }

    [Fact]
    public async Task Inicio_permite_abrir_una_venta_reciente_consultar_un_pendiente_y_volver_al_resumen()
    {
        var shell = CreateShell(RespondHealthy);
        var dashboard = shell.Dashboard;
        await dashboard.ReloadForTestAsync();

        dashboard.OpenSaleDetailCommand.Execute(dashboard.SalesRows[0]);

        var detail = Assert.IsType<SaleDetailViewModel>(shell.Content);
        Assert.False(shell.IsDashboard);
        Assert.True(shell.IsDashboardDestination);
        Assert.Equal("Detalle de venta", shell.WorkspaceTitle);

        detail.BackCommand.Execute(null);
        Assert.Same(dashboard, shell.Content);
        Assert.True(shell.IsDashboard);

        var lowStockPending = dashboard.PendingItems.Single(item => item.Action == "Ver productos bajo mínimo");
        lowStockPending.Open.Execute(null);

        var stock = Assert.IsType<StockViewModel>(shell.Content);
        Assert.True(stock.BelowMinimumOnly);
        Assert.Equal("Existencias bajo mínimo", shell.WorkspaceTitle);
        Assert.True(shell.IsDashboardDestination);

        shell.ReturnHomeCommand.Execute(null);
        Assert.Same(dashboard, shell.Content);
        Assert.True(shell.IsDashboard);

        var payablesPending = dashboard.PendingItems.Single(item => item.Action == "Ver cuentas por pagar");
        payablesPending.Open.Execute(null);
        Assert.IsType<PayablesViewModel>(shell.Content);
    }

    [Fact]
    public void Estado_de_conexion_refleja_ausencia_de_canal_en_directo_y_se_limpia_al_desactivar()
    {
        var shell = CreateShell(RespondHealthy);
        var dashboard = shell.Dashboard;

        dashboard.Activate();

        Assert.False(dashboard.IsConnected);
        Assert.True(dashboard.IsOffline);
        Assert.NotEqual("En directo", dashboard.ConnectionLabel);

        dashboard.Deactivate();

        Assert.False(dashboard.IsConnected);
        Assert.Equal("Sin conexión", dashboard.ConnectionLabel);
    }

    internal static ShellViewModel CreateShell(Func<HttpRequestMessage, HttpResponseMessage> responder, IDashboardRealtime? realtime = null)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SetProfile("Ana Administradora");
        session.SelectTenant(TenantId, "Comercial Andina Demo S.A.");
        session.SetTenantDetails(FullPermissions, AllFeatures);

        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(responder),
        };
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        var auth = new StubAuth();
        var pages = new PageFactory(api, session, auth, realtime);
        var tenant = new CurrentTenant(TenantId, session.TenantName!, "Active", AllFeatures, FullPermissions);
        return new ShellViewModel(session, pages, tenant, auth, api);
    }

    internal static HttpResponseMessage RespondHealthy(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/api/v1/sales/report")
        {
            return Json(HttpStatusCode.OK, $$$"""
                {
                  "from": "2026-12-01",
                  "to": "2026-12-09",
                  "summary": { "count": 2, "subtotal": 152.66, "taxTotal": 22.90, "total": 175.56 },
                  "items": {
                    "items": [
                      {
                        "id": "{{{SaleId}}}",
                        "number": "V-0195a0000000700080000000d101",
                        "customerName": "Librería Horizonte (demo)",
                        "saleDate": "2026-12-09",
                        "status": "Confirmed",
                        "subtotal": 78.00,
                        "taxTotal": 11.70,
                        "total": 89.70
                      }
                    ],
                    "totalCount": 2,
                    "page": 1,
                    "pageSize": 8
                  }
                }
                """);
        }

        if (path == "/api/v1/sales/overdue")
        {
            return Json(HttpStatusCode.OK, """
                { "items": [], "totalCount": 0, "page": 1, "pageSize": 50 }
                """);
        }

        if (path == "/api/v1/purchase-payables/documents")
        {
            return Json(HttpStatusCode.OK, """
                {
                  "items": [
                    {
                      "id": "0195a000-0000-7000-8000-00000000d201",
                      "number": "CMP-001",
                      "supplierId": "0195a000-0000-7000-8000-00000000d301",
                      "supplierName": "Papelera del Valle",
                      "purchaseDate": "2026-12-01",
                      "dueDate": "2026-12-20",
                      "totalCost": 200.00,
                      "balance": 188.15
                    },
                    {
                      "id": "0195a000-0000-7000-8000-00000000d202",
                      "number": "CMP-002",
                      "supplierId": "0195a000-0000-7000-8000-00000000d302",
                      "supplierName": "Suministros Estación",
                      "purchaseDate": "2026-12-02",
                      "dueDate": "2026-12-22",
                      "totalCost": 100.00,
                      "balance": 100.00
                    }
                  ],
                  "totalCount": 2,
                  "page": 1,
                  "pageSize": 50
                }
                """);
        }

        if (path == "/api/v1/stock")
        {
            return Json(HttpStatusCode.OK, $$$"""
                {
                  "warehouse": { "id": "{{{WarehouseId}}}", "code": "MATRIZ", "name": "Bodega Principal", "isDefault": true, "isActive": true },
                  "items": { "items": [], "totalCount": 1, "page": 1, "pageSize": 1 }
                }
                """);
        }

        if (path == "/api/v1/tenant/branches")
        {
            return Json(HttpStatusCode.OK, """
                [{ "id": "0195a000-0000-7000-8000-00000000d401", "code": "MATRIZ", "name": "Matriz Quito", "address": null, "city": "Quito", "isActive": true }]
                """);
        }

        if (path == "/api/v1/tenant/taxpayers")
        {
            return Json(HttpStatusCode.OK, """
                [{
                  "id": "0195a000-0000-7000-8000-00000000d501",
                  "ruc": "1790012345001",
                  "legalName": "Comercial Andina Demo S.A.",
                  "tradeName": "Comercial Andina",
                  "kind": "SociedadPrivada",
                  "keepsAccounting": true,
                  "isWithholdingAgent": false,
                  "specialTaxpayerResolution": null,
                  "taxRegimeCode": "GENERAL",
                  "validFrom": "2026-01-01",
                  "establishments": [{
                    "id": "0195a000-0000-7000-8000-00000000d502",
                    "code": "001",
                    "name": "Matriz",
                    "address": "Quito",
                    "branchId": "0195a000-0000-7000-8000-00000000d401",
                    "isActive": true,
                    "emissionPoints": [{ "id": "0195a000-0000-7000-8000-00000000d503", "code": "001", "description": "Caja 1", "isActive": true }]
                  }]
                }]
                """);
        }

        if (path == $"/api/v1/sales/{SaleId:D}")
        {
            return Json(HttpStatusCode.OK, $$$"""
                {
                  "id": "{{{SaleId}}}",
                  "number": "V-0195a0000000700080000000d101",
                  "customerName": "Librería Horizonte (demo)",
                  "customerId": "0195a000-0000-7000-8000-00000000d601",
                  "saleDate": "2026-12-09",
                  "status": "Confirmed",
                  "subtotal": 78.00,
                  "taxTotal": 11.70,
                  "total": 89.70,
                  "electronicStatus": "NotRequested",
                  "stockMovementId": null,
                  "journalEntryId": null,
                  "invoiceSequential": null,
                  "accessKey": null,
                  "establishmentCode": null,
                  "emissionPointCode": null,
                  "lines": [],
                  "isCredit": false,
                  "dueDate": null
                }
                """);
        }

        return Json(HttpStatusCode.OK, "[]");
    }

    internal static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    internal sealed class StubAuth : IAuthenticationService
    {
        public bool IsAuthenticated => true;

        public event EventHandler<SessionEndedEventArgs>? SessionEnded
        {
            add { }
            remove { }
        }

        public Task<SignInResult> SignInAsync(string email, string password, CancellationToken cancellationToken) =>
            Task.FromResult(SignInResult.Success);

        public Task SignOutAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
