using System.Net;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Accounting.Views;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>Libro diario: desde cada partida se llega a la venta, la compra o el asiento original que la generó.</summary>
public sealed class JournalSourceFrontendTests
{
    private const string SaleId = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string PurchaseId = "bbbbbbbb-0000-0000-0000-000000000002";
    private const string OriginalId = "cccccccc-0000-0000-0000-000000000003";

    private static string Entry(string id, string module, string type, string sourceId, string description) => $$"""
        {
          "id": "{{id}}", "accountingDate": "2026-12-10", "description": "{{description}}", "status": "Posted",
          "sourceModule": "{{module}}", "sourceDocumentType": "{{type}}", "sourceDocumentId": "{{sourceId}}",
          "postedAtUtc": "2026-12-10T10:00:00+00:00", "totalDebit": 50, "totalCredit": 50,
          "lines": [
            { "lineNumber": 1, "accountId": "22222222-2222-2222-2222-222222222222", "accountCode": "1.1.01",
              "accountName": "Caja", "debit": 50, "credit": 0, "memo": null },
            { "lineNumber": 2, "accountId": "33333333-3333-3333-3333-333333333333", "accountCode": "4.1.01",
              "accountName": "Ventas", "debit": 0, "credit": 50, "memo": null }
          ]
        }
        """;

    private static readonly string Entries = string.Join(",",
        Entry("10000000-0000-0000-0000-000000000001", "sales", "sale", SaleId, "Venta al contado V-1"),
        Entry("10000000-0000-0000-0000-000000000002", "purchases", "receipt", PurchaseId, "Compra C-7"),
        Entry("10000000-0000-0000-0000-000000000003", "accounting", "reversal", OriginalId, "Reverso de la venta V-0"),
        Entry("10000000-0000-0000-0000-000000000004", "accounting", "manual", "dddddddd-0000-0000-0000-000000000004", "Ajuste manual"));

    private static HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var url = request.RequestUri!.PathAndQuery;
        if (url.StartsWith("/api/v1/journal-entries?", StringComparison.Ordinal))
        {
            return OperationsDashboardFrontendTests.Json(HttpStatusCode.OK,
                $$"""{"items":[{{Entries}}],"totalCount":4,"page":1,"pageSize":20}""");
        }

        if (url == $"/api/v1/journal-entries/{OriginalId}")
        {
            return OperationsDashboardFrontendTests.Json(HttpStatusCode.OK,
                Entry(OriginalId, "sales", "sale", SaleId, "Venta a crédito V-0"));
        }

        if (url == $"/api/v1/purchases/{PurchaseId}")
        {
            return OperationsDashboardFrontendTests.Json(HttpStatusCode.OK, $$"""
                { "id": "{{PurchaseId}}", "number": "C-7", "supplierName": "Papelera del Valle", "purchaseDate": "2026-12-09",
                  "status": "Confirmed", "totalCost": 1234.5 }
                """);
        }

        return OperationsDashboardFrontendTests.Json(HttpStatusCode.NotFound, """{ "title": "No encontrado", "status": 404 }""");
    }

    private static JournalViewModel Create(string[] permissions, List<Guid>? openedSales = null)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(OperationsDashboardFrontendTests.TenantId, "Comercial Andina Demo S.A.");
        session.SetTenantDetails(permissions, ["accounting", "sales", "purchases"]);
        var api = new ErpApiClient(new HttpClient(new OperationsDashboardFrontendTests.StubHandler(Respond))
        {
            BaseAddress = new Uri("https://api.test/"),
        });
        return new JournalViewModel(new JournalApi(api), new GeneralLedgerApi(api), session,
            openedSales is null ? null : openedSales.Add);
    }

    [Fact]
    public async Task Cada_partida_ofrece_ir_a_su_documento_segun_el_origen()
    {
        var vm = Create(["accounting.journal.read", "sales.invoices.read", "purchases.documents.read"], []);
        await vm.LoadCommand.ExecutionTask!;

        Assert.Equal(["Ver venta", "Ver compra", "Ver asiento original", null], vm.BookEntries.Select(b => b.SourceAction));
    }

    [Fact]
    public async Task Ver_venta_abre_el_detalle_de_la_venta()
    {
        var opened = new List<Guid>();
        var vm = Create(["accounting.journal.read", "sales.invoices.read"], opened);
        await vm.LoadCommand.ExecutionTask!;

        await vm.OpenSourceCommand.ExecuteAsync(vm.BookEntries[0]);

        Assert.Equal([Guid.Parse(SaleId)], opened);
        Assert.False(vm.HasSource);
    }

    [Fact]
    public async Task Ver_compra_y_asiento_original_muestran_un_resumen()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var vm = Create(["accounting.journal.read", "sales.invoices.read", "purchases.documents.read"], []);
            var window = HeadlessUi.Show(new JournalView { DataContext = vm }, 1366, 768);
            await HeadlessUi.WaitUntilAsync(() => vm.BookEntries.Count == 4 && !vm.IsBusy);

            await vm.OpenSourceCommand.ExecuteAsync(vm.BookEntries[1]);
            Assert.Equal("Compra C-7", vm.Source!.Title);
            Assert.Equal("Origen de la partida 3", vm.Source.Caption);
            Assert.Equal(["Papelera del Valle", "09/12/2026", "Confirmada", "USD 1.234,50"], vm.Source.Rows.Select(r => r.Value));
            HeadlessUi.Render(window);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Compra C-7" && t.IsEffectivelyVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Content is "Ver compra" && b.IsEffectivelyVisible);

            await vm.OpenSourceCommand.ExecuteAsync(vm.BookEntries[2]);
            Assert.Equal("Asiento original", vm.Source!.Title);
            Assert.Equal("Venta a crédito V-0", vm.Source.Rows.Single(r => r.Label == "Detalle").Value);
            Assert.Equal("Ventas, venta", vm.Source.Rows.Single(r => r.Label == "Origen").Value);

            vm.CloseSourceCommand.Execute(null);
            Assert.False(vm.HasSource);
            window.Close();
        });
    }

    [Fact]
    public async Task Sin_permisos_de_ventas_ni_compras_no_ofrece_esos_enlaces()
    {
        var vm = Create(["accounting.journal.read"], []);
        await vm.LoadCommand.ExecutionTask!;

        Assert.Equal([null, null, "Ver asiento original", null], vm.BookEntries.Select(b => b.SourceAction));
    }
}
