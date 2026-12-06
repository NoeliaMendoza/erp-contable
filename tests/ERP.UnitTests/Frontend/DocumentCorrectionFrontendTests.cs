using System.Net;
using System.Text.Json;
using ERP.Frontend.Modules.Purchases;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Ui.ViewModels;
using ERP.Frontend.Shared.Api;
using static ERP.UnitTests.Frontend.InventoryFrontendTests;

namespace ERP.UnitTests.Frontend;

public sealed class DocumentCorrectionFrontendTests
{
    private static readonly DateOnly Date = new(2026, 12, 2);

    [Theory]
    [InlineData(true, false, "/api/v1/purchases/", "purchaseLineId")]
    [InlineData(false, false, "/api/v1/sales/", "saleLineId")]
    [InlineData(true, true, "/api/v1/purchases/", "purchaseLineId")]
    [InlineData(false, true, "/api/v1/sales/", "saleLineId")]
    public async Task Formulario_envia_la_correccion_al_endpoint_del_documento(bool purchase, bool full, string prefix, string lineProperty)
    {
        var id = Guid.NewGuid();
        var line = new CorrectionLineInput(Guid.NewGuid(), "Cuaderno", 4m) { Quantity = "1,25" };
        var unused = new CorrectionLineInput(Guid.NewGuid(), "Carpeta", 3m);
        var journal = Guid.NewGuid();
        string? body = null;
        string? path = null;
        var handler = new StubHandler(request =>
        {
            path = request.RequestUri!.AbsolutePath;
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return purchase
                ? Json(HttpStatusCode.OK, $$"""{"journalEntryId":"{{journal}}","totalCost":3.75}""")
                : Json(HttpStatusCode.OK, """{"stockCost":0,"creditNote":{"reference":"NC-SIM-01","total":0}}""");
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") };
        var api = new ErpApiClient(client);
        var vm = new DocumentCorrectionViewModel(purchase, purchase ? new PurchasesApi(api).CorrectAsync : new SalesApi(api).CorrectAsync);
        vm.Open(id, "DOC-01", Date, [line, unused]);
        vm.Reason = "  Devolución aceptada  ";
        vm.SupplierReference = purchase ? " NC-PROV-01 " : null;
        vm.RefundConfirmed = true;
        vm.IsFull = full;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal($"{prefix}{id:D}/{(full ? "cancel" : "returns")}", path);
        using var json = JsonDocument.Parse(Assert.IsType<string>(body));
        var request = json.RootElement;
        Assert.Equal("Devolución aceptada", request.GetProperty("reason").GetString());
        Assert.True(request.GetProperty("refundConfirmed").GetBoolean());
        Assert.NotEqual(Guid.Empty, request.GetProperty("correctionId").GetGuid());
        var items = request.GetProperty("lines");
        if (full)
        {
            Assert.Equal(0, items.GetArrayLength());
        }
        else
        {
            var item = Assert.Single(items.EnumerateArray());
            Assert.Equal(line.Id, item.GetProperty(lineProperty).GetGuid());
            Assert.Equal(1.25m, item.GetProperty("quantity").GetDecimal());
        }

        if (purchase)
        {
            Assert.Equal("NC-PROV-01", request.GetProperty("supplierCreditNoteReference").GetString());
            Assert.Contains(journal.ToString(), vm.ResultMessage, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("NC-SIM-01", vm.ResultMessage, StringComparison.Ordinal);
            Assert.Contains("Sin asiento", vm.ResultMessage, StringComparison.Ordinal);
        }

        Assert.False(vm.IsOpen);
        Assert.False(vm.AwaitingResult);
    }

    [Fact]
    public async Task Una_respuesta_incierta_conserva_el_documento_y_el_contenido_original_hasta_el_reintento()
    {
        var sent = new List<(Guid Id, DocumentCorrectionRequest Request)>();
        var vm = new DocumentCorrectionViewModel(false, (id, request) =>
        {
            sent.Add((id, request));
            return sent.Count == 1
                ? Task.FromException<DocumentCorrectionResult>(new ApiException(HttpStatusCode.ServiceUnavailable, "Conexión interrumpida", null))
                : Task.FromResult(new DocumentCorrectionResult(null, Guid.NewGuid(), 0m));
        });
        var id = Guid.NewGuid();
        var line = new CorrectionLineInput(Guid.NewGuid(), "Cuaderno", 4m) { Quantity = "2" };
        vm.Open(id, "V-01", Date, [line]);
        vm.Reason = "Reintegro";
        vm.RefundConfirmed = true;

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsOpen);
        Assert.True(vm.AwaitingResult);
        vm.CloseCommand.Execute(null);
        vm.Open(Guid.NewGuid(), "V-02", Date, []);
        line.Quantity = "3";
        vm.IsFull = true;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(2, sent.Count);
        Assert.Equal((id, sent[0].Request), sent[1]);
        Assert.Equal(2m, Assert.Single(sent[1].Request.Lines).Quantity);
        Assert.False(vm.AwaitingResult);
    }

    [Fact]
    public async Task Formulario_rechaza_datos_incompletos_y_permite_corregir_tras_un_422()
    {
        var sent = new List<DocumentCorrectionRequest>();
        var vm = new DocumentCorrectionViewModel(true, (_, request) =>
        {
            sent.Add(request);
            return sent.Count == 1
                ? Task.FromException<DocumentCorrectionResult>(new ApiException(HttpStatusCode.UnprocessableEntity, "Cantidad supera el saldo pendiente", null))
                : Task.FromResult(new DocumentCorrectionResult(Guid.NewGuid(), Guid.NewGuid(), 3m));
        });
        var line = new CorrectionLineInput(Guid.NewGuid(), "Cuaderno", 4m);
        vm.Open(Guid.NewGuid(), "C-01", Date, [line]);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("motivo", vm.ErrorMessage, StringComparison.Ordinal);
        vm.Reason = "Reintegro";
        vm.RefundConfirmed = true;
        vm.SupplierReference = "NC-01";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("al menos una línea", vm.ErrorMessage, StringComparison.Ordinal);
        line.Quantity = "5";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("cantidad de Cuaderno", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(sent);

        line.Quantity = "2";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsOpen);
        Assert.False(vm.AwaitingResult);
        Assert.Equal("Cantidad supera el saldo pendiente", vm.ErrorMessage);
        line.Quantity = "1";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(sent[0].CorrectionId, sent[1].CorrectionId);
        Assert.Equal(1m, Assert.Single(sent[1].Lines).Quantity);
        Assert.False(vm.IsOpen);

        vm.Open(Guid.NewGuid(), "C-02", Date, []);
        vm.CloseCommand.Execute(null);
        Assert.False(vm.IsOpen);
    }
}
