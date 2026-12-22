using System.Net;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Purchases;
using ERP.Frontend.Modules.Purchases.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class PurchasesFrontendTests
{
    private const string Page = """{"items":[],"totalCount":0,"page":1,"pageSize":20}""";
    private const string IdentificationTypes = """[{"sriCode":"04","name":"RUC"},{"sriCode":"05","name":"Cédula"},{"sriCode":"06","name":"Pasaporte"},{"sriCode":"08","name":"Identificación del exterior"}]""";
    private const string Created = """{"id":"0195a000-0000-7000-8000-000000000001","identificationType":"06","identificationNumber":"AB123","name":"Proveedor","email":null,"phone":null,"address":null,"isActive":true}""";

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(false, true, true, true)]
    public async Task Registrar_carga_catalogos_y_envia_las_lineas_del_borrador(bool credit, bool fiscal, bool withhold, bool withholdVat)
    {
        var requests = new List<HttpRequestMessage>();
        var draft = DraftPurchase();
        var product = new ProductItem(draft.Lines[0].ProductId, "CUAD", "Cuaderno", "Product",
            Guid.NewGuid(), "UND", "Unidad", 5m, true, "ZeroRated", null, null, null, null, null, true, null);
        var supplier = new SupplierItem(draft.SupplierId, "06", "AB123", "Proveedor", null, null, null, true);
        var api = CreateApi(["purchases.documents.register"], requests, request =>
        {
            if (request.Method == HttpMethod.Post)
                return Json(HttpStatusCode.Created, JsonSerializer.Serialize(draft));
            return request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/suppliers" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = new[] { supplier } })),
                "/api/v1/products" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = new[] { product } })),
                _ => Json(HttpStatusCode.OK, Page),
            };
        }, out var session);
        var vm = new PurchasesViewModel(new PurchasesApi(api), new InventoryApi(api), session);
        await WaitForIdleAsync(vm);

        await vm.RegisterCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ErrorMessage);
        vm.SelectedSupplier = Assert.Single(vm.Suppliers);
        await vm.RegisterCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ErrorMessage);
        vm.AddLineCommand.Execute(null);
        Assert.NotNull(vm.ErrorMessage);
        vm.SelectedProduct = Assert.Single(vm.Products);
        vm.QuantityText = "0";
        vm.AddLineCommand.Execute(null);
        Assert.Empty(vm.Lines);
        vm.QuantityText = "10";
        vm.UnitCostText = "-3";
        vm.AddLineCommand.Execute(null);
        Assert.Empty(vm.Lines);
        vm.UnitCostText = "3";
        vm.AddLineCommand.Execute(null);
        vm.AddLineCommand.Execute(null);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Equal(30m, vm.DraftTotal);
        vm.RemoveLineCommand.Execute(Assert.Single(vm.Lines));
        Assert.Equal(0m, vm.DraftTotal);
        vm.AddLineCommand.Execute(null);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);

        vm.IsCredit = credit;
        if (credit)
        {
            await vm.RegisterCommand.ExecuteAsync(null);
            Assert.Contains("vencimiento", vm.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
            vm.DueDate = new DateTime(2032, 3, 30);
        }
        if (fiscal)
        {
            vm.IncludeFiscalDocument = true;
            await vm.RegisterCommand.ExecuteAsync(null);
            Assert.Contains("datos fiscales", vm.ErrorMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
            var form = vm.FiscalForm;
            form.RegistrationDate = new DateTime(2032, 3, 5);
            form.IssueDate = new DateTime(2032, 3, 4);
            form.DocumentType = "01";
            form.SupportCode = "06";
            form.Establishment = "001";
            form.EmissionPoint = "002";
            form.Sequential = "000000012";
            form.Authorization = "1234567890";
            form.NotSubjectBase = form.ZeroRateBase = form.ExemptBase = form.Ice = 0;
            form.TaxedBase = 30;
            form.Vat = 4.5m;
            form.DocumentTotal = 34.5m;
            form.PaymentMethodCodes = "01, 20";
            form.IncludeAtsClassification = true;
            form.RelatedParty = "No";
            form.ResidentPayment = "Sí";
            form.WithholdingsComplete = true;
            if (withhold)
            {
                var air = form.IncomeWithholding;
                air.Include = true;
                await vm.RegisterCommand.ExecuteAsync(null);
                Assert.Contains("retención", vm.ErrorMessage, StringComparison.Ordinal);
                Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
                air.IssueDate = new DateTime(2032, 3, 6);
                air.Establishment = "001";
                air.EmissionPoint = "002";
                air.Sequential = "000000004";
                air.Authorization = "1234567890";
                air.AddLineCommand.Execute(null);
                Assert.NotNull(air.LineError);
                air.Code = "312";
                air.Basis = 20m;
                air.Rate = 2m;
                air.Amount = 0.4m;
                air.AddLineCommand.Execute(null);
                Assert.Null(air.LineError);
                air.Code = "312C";
                air.Basis = 10m;
                air.Rate = 1.75m;
                air.Amount = 0.18m;
                await vm.RegisterCommand.ExecuteAsync(null);
                Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
                air.AddLineCommand.Execute(null);
            }
            if (withholdVat)
            {
                var vat = form.VatWithholding;
                vat.Include = true;
                await vm.RegisterCommand.ExecuteAsync(null);
                Assert.Contains("retención", vm.ErrorMessage, StringComparison.Ordinal);
                Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
                vat.IssueDate = new DateTime(2032, 3, 6);
                vat.Establishment = "001";
                vat.EmissionPoint = "002";
                vat.Sequential = "000000005";
                vat.Authorization = "1234567891";
                vat.Code = "1";
                vat.Basis = 4.5m;
                vat.Rate = 30m;
                vat.Amount = 1.35m;
                vat.AddLineCommand.Execute(null);
            }
        }
        await vm.RegisterCommand.ExecuteAsync(null);

        var post = Assert.Single(requests, request => request.Method == HttpMethod.Post);
        Assert.Equal("/api/v1/purchases", post.RequestUri!.AbsolutePath);
        using var body = JsonDocument.Parse(await post.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(supplier.Id, body.RootElement.GetProperty("supplierId").GetGuid());
        var line = Assert.Single(body.RootElement.GetProperty("lines").EnumerateArray());
        Assert.Equal(product.Id, line.GetProperty("productId").GetGuid());
        Assert.Equal(10m, line.GetProperty("quantity").GetDecimal());
        Assert.Equal(3m, line.GetProperty("unitCost").GetDecimal());
        if (credit)
            Assert.Equal("2032-03-30", body.RootElement.GetProperty("dueDate").GetString());
        else
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("dueDate").ValueKind);
        var fiscalBody = body.RootElement.GetProperty("fiscalDocument");
        if (fiscal)
        {
            Assert.Equal("2032-03-05", body.RootElement.GetProperty("purchaseDate").GetString());
            Assert.Equal("2032-03-04", fiscalBody.GetProperty("issueDate").GetString());
            Assert.Equal("000000012", fiscalBody.GetProperty("sequential").GetString());
            Assert.Equal(4.5m, fiscalBody.GetProperty("vat").GetDecimal());
            Assert.Equal(34.5m, fiscalBody.GetProperty("documentTotal").GetDecimal());
            var classification = fiscalBody.GetProperty("atsClassification");
            Assert.False(classification.GetProperty("relatedParty").GetBoolean());
            Assert.True(classification.GetProperty("residentPayment").GetBoolean());
            Assert.True(classification.GetProperty("withholdingsComplete").GetBoolean());
            Assert.Equal(["01", "20"], fiscalBody.GetProperty("paymentMethodCodes").EnumerateArray().Select(item => item.GetString()));
            var incomeWithholding = fiscalBody.GetProperty("incomeWithholding");
            if (withhold)
            {
                Assert.Equal("000000004", incomeWithholding.GetProperty("sequential").GetString());
                var concepts = incomeWithholding.GetProperty("lines").EnumerateArray().ToArray();
                Assert.Equal(["312", "312C"], concepts.Select(item => item.GetProperty("code").GetString()));
                Assert.Equal(0.58m, concepts.Sum(item => item.GetProperty("amount").GetDecimal()));
            }
            else
                Assert.Equal(JsonValueKind.Null, incomeWithholding.ValueKind);
            var vatWithholding = fiscalBody.GetProperty("vatWithholding");
            if (withholdVat)
            {
                Assert.Equal("000000005", vatWithholding.GetProperty("sequential").GetString());
                var vatLine = Assert.Single(vatWithholding.GetProperty("lines").EnumerateArray());
                Assert.Equal("1", vatLine.GetProperty("code").GetString());
                Assert.Equal(4.5m, vatLine.GetProperty("basis").GetDecimal());
                Assert.Equal(1.35m, vatLine.GetProperty("amount").GetDecimal());
            }
            else
                Assert.Equal(JsonValueKind.Null, vatWithholding.ValueKind);
        }
        else
            Assert.Equal(JsonValueKind.Null, fiscalBody.ValueKind);
        Assert.Equal(draft.Id, Assert.Single(vm.Purchases).Id);
        Assert.Empty(vm.Lines);
        Assert.Null(vm.SelectedSupplier);
        Assert.False(vm.IsCredit);
        Assert.Null(vm.DueDate);
        Assert.False(vm.IncludeFiscalDocument);
        Assert.Null(vm.FiscalForm.DocumentTotal);
        Assert.Empty(vm.FiscalForm.IncomeWithholding.Lines);
        Assert.Empty(vm.FiscalForm.VatWithholding.Lines);
    }

    [Fact]
    public async Task Borrador_acumula_lotes_y_valida_series_por_unidad()
    {
        var requests = new List<HttpRequestMessage>();
        var lotProduct = new ProductItem(Guid.NewGuid(), "MED", "Medicina", "Product",
            Guid.NewGuid(), "UND", "Unidad", 5m, true, "ZeroRated", null, null, null, null, null, true, null, TrackingMode: "Lot");
        var serialProduct = lotProduct with { Id = Guid.NewGuid(), Sku = "TEL", Name = "Teléfono", TrackingMode = "Serial" };
        var mainWarehouse = new WarehouseItem(Guid.NewGuid(), "MAIN", "Principal", true, true);
        var api = CreateApi(["purchases.documents.register", "inventory.kardex.read"], requests, request =>
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/products" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = new[] { lotProduct, serialProduct } })),
                "/api/v1/warehouses" => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new[]
                {
                    mainWarehouse,
                    new WarehouseItem(Guid.NewGuid(), "OLD", "Inactiva", false, false),
                })),
                _ => Json(HttpStatusCode.OK, Page),
            }, out var session);
        var vm = new PurchasesViewModel(new PurchasesApi(api), new InventoryApi(api), session);
        await WaitForIdleAsync(vm);

        Assert.Equal(mainWarehouse.Id, Assert.Single(vm.Warehouses).Id);
        Assert.Equal(mainWarehouse.Id, vm.SelectedWarehouse!.Id);

        vm.SelectedProduct = vm.Products.Single(p => p.TracksLots);
        vm.QuantityText = "2";
        vm.UnitCostText = "3";
        vm.AddLineCommand.Execute(null);
        Assert.Equal("Indique el código y el vencimiento del lote.", vm.ErrorMessage);

        vm.LotCode = " L-01 ";
        vm.LotExpiration = new DateTime(2027, 1, 31);
        vm.AddLineCommand.Execute(null);
        Assert.Null(vm.ErrorMessage);
        Assert.Null(vm.LotCode);

        vm.LotCode = "l-01";
        vm.LotExpiration = new DateTime(2027, 2, 28);
        vm.QuantityText = "1";
        vm.AddLineCommand.Execute(null);
        Assert.StartsWith("Use un código distinto por lote", vm.ErrorMessage, StringComparison.Ordinal);

        vm.LotCode = "L-02";
        vm.AddLineCommand.Execute(null);
        var lotLine = Assert.Single(vm.Lines);
        Assert.Equal(3m, lotLine.Quantity);
        Assert.Equal("L-01 × 2, L-02 × 1", lotLine.LotSummary);

        vm.SelectedProduct = vm.Products.Single(p => p.TracksSerials);
        vm.QuantityText = "2";
        vm.SerialNumbersText = "SN-1";
        vm.AddLineCommand.Execute(null);
        Assert.Equal("Ingrese un número de serie por unidad, con una serie por línea.", vm.ErrorMessage);
        vm.SerialNumbersText = "SN-1\nSN-2";
        vm.AddLineCommand.Execute(null);
        Assert.Equal(["SN-1", "SN-2"], vm.Lines[1].SerialNumbers!);
    }

    [Fact]
    public async Task Buscar_y_paginar_consulta_la_API_con_la_pagina_y_el_texto_correctos()
    {
        var requests = new List<HttpRequestMessage>();
        var api = CreateApi(["purchases.documents.read"], requests, _ =>
            Json(HttpStatusCode.OK, """{"items":[],"totalCount":21,"page":1,"pageSize":20,"totalPages":2}"""), out var session);
        var vm = new PurchasesViewModel(new PurchasesApi(api), new InventoryApi(api), session);
        await WaitForIdleAsync(vm);

        await vm.NextPageCommand.ExecuteAsync(null);
        Assert.True(vm.CanGoPrevious);
        Assert.False(vm.CanGoNext);
        await vm.PreviousPageCommand.ExecuteAsync(null);
        Assert.False(vm.CanGoPrevious);
        vm.Search = "proveedor uno";
        await vm.SearchNowCommand.ExecuteAsync(null);

        Assert.Equal(1, vm.Page);
        Assert.Contains(requests, request => request.RequestUri!.Query.Contains("page=2", StringComparison.Ordinal));
        Assert.Contains("search=proveedor%20uno", requests[^1].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Confirmar_recepcion_envia_la_empresa_activa_y_actualiza_el_borrador()
    {
        var requests = new List<HttpRequestMessage>();
        var draft = DraftPurchase();
        var confirmed = draft with { Status = "Confirmed", StockMovementId = Guid.NewGuid(), JournalEntryId = Guid.NewGuid() };
        var api = CreateApi(["purchases.documents.read", "purchases.documents.register"], requests, request =>
            request.Method == HttpMethod.Post
                ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(confirmed))
                : PurchasePage(request, draft), out var session);
        var vm = new PurchasesViewModel(new PurchasesApi(api), new InventoryApi(api), session);
        await WaitForIdleAsync(vm);
        var purchase = Assert.Single(vm.Purchases);

        vm.AskConfirmationCommand.Execute(purchase);
        vm.CancelConfirmationCommand.Execute(null);
        Assert.Null(vm.PendingConfirmation);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Post);
        vm.AskConfirmationCommand.Execute(purchase);
        await vm.ConfirmCommand.ExecuteAsync(null);

        var post = Assert.Single(requests, request => request.Method == HttpMethod.Post);
        Assert.Equal($"/api/v1/purchases/{draft.Id:D}/confirm", post.RequestUri!.AbsolutePath);
        Assert.Equal(session.TenantId.ToString(), Assert.Single(post.Headers.GetValues(SessionHeadersHandler.TenantHeader)));
        var updated = Assert.Single(vm.Purchases);
        Assert.False(updated.IsDraft);
        Assert.Equal("Confirmada", updated.StatusLabel);
        Assert.Equal(30m, updated.TotalCost);
        Assert.Contains("30", vm.SuccessMessage);
        vm.AskConfirmationCommand.Execute(updated);
        Assert.Null(vm.PendingConfirmation);
    }

    [Fact]
    public async Task Completa_datos_fiscales_de_compra_confirmada_y_actualiza_la_lista()
    {
        var requests = new List<HttpRequestMessage>();
        var purchase = DraftPurchase() with { Status = "Confirmed" };
        var fiscal = new PurchaseFiscalDocumentRecord("01", "06", purchase.PurchaseDate, "001", "001", "000000001",
            "1234567890", 0m, 0m, purchase.TotalCost, 0m, 0m, 0m, purchase.TotalCost, "06", "AB123",
            [], RelatedParty: false, ResidentPayment: true, WithholdingsComplete: true);
        var updated = purchase with { FiscalDocument = fiscal };
        var api = CreateApi(["purchases.documents.read", "purchases.documents.register"], requests, request =>
            request.Method == HttpMethod.Put
                ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(updated))
                : PurchasePage(request, purchase), out var session);
        var vm = new PurchasesViewModel(new PurchasesApi(api), new InventoryApi(api), session);
        await WaitForIdleAsync(vm);

        var currentPurchase = Assert.Single(vm.Purchases);
        vm.ViewingPurchase = currentPurchase;
        vm.OpenFiscalCorrectionCommand.Execute(currentPurchase);
        Assert.Equal(purchase.PurchaseDate.ToDateTime(TimeOnly.MinValue), vm.FiscalCorrectionForm.IssueDate);
        Assert.Equal(vm.FiscalCorrectionForm.IssueDate, vm.FiscalCorrectionForm.RegistrationDate);

        await vm.CompleteFiscalDocumentCommand.ExecuteAsync(null);
        Assert.Contains("Complete los datos del comprobante fiscal", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Put);

        var form = vm.FiscalCorrectionForm;
        form.IncomeWithholding.Include = true;
        await vm.CompleteFiscalDocumentCommand.ExecuteAsync(null);
        Assert.Contains("Complete cada retención", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Put);

        form.DocumentType = "01";
        form.SupportCode = "06";
        form.Establishment = "001";
        form.EmissionPoint = "001";
        form.Sequential = "000000001";
        form.Authorization = "1234567890";
        form.NotSubjectBase = 0m;
        form.ZeroRateBase = 0m;
        form.TaxedBase = purchase.TotalCost;
        form.ExemptBase = 0m;
        form.Ice = 0m;
        form.Vat = 0m;
        form.DocumentTotal = purchase.TotalCost;
        form.IncludeAtsClassification = true;
        form.RelatedParty = "No";
        form.ResidentPayment = form.YesNoOptions[0];
        form.WithholdingsComplete = true;
        var incomeWithholding = form.IncomeWithholding;
        incomeWithholding.IssueDate = purchase.PurchaseDate.ToDateTime(TimeOnly.MinValue);
        incomeWithholding.Establishment = "001";
        incomeWithholding.EmissionPoint = "001";
        incomeWithholding.Sequential = "000000002";
        incomeWithholding.Authorization = "1234567891";
        incomeWithholding.Code = "312";
        incomeWithholding.Basis = purchase.TotalCost;
        incomeWithholding.Rate = 1m;
        incomeWithholding.Amount = 0.30m;
        incomeWithholding.AddLineCommand.Execute(null);

        await vm.CompleteFiscalDocumentCommand.ExecuteAsync(null);

        var put = Assert.Single(requests, request => request.Method == HttpMethod.Put);
        Assert.Equal($"/api/v1/purchases/{purchase.Id:D}/fiscal-document", put.RequestUri!.AbsolutePath);
        using var body = JsonDocument.Parse(await put.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("01", body.RootElement.GetProperty("documentType").GetString());
        Assert.Equal(purchase.TotalCost, body.RootElement.GetProperty("documentTotal").GetDecimal());
        Assert.True(body.RootElement.GetProperty("atsClassification").GetProperty("residentPayment").GetBoolean());
        Assert.Equal("312", Assert.Single(body.RootElement.GetProperty("incomeWithholding").GetProperty("lines").EnumerateArray())
            .GetProperty("code").GetString());
        Assert.Null(vm.CompletingFiscalPurchase);
        Assert.NotNull(Assert.Single(vm.Purchases).FiscalDocument);
        Assert.NotNull(vm.ViewingPurchase?.FiscalDocument);
        Assert.Contains(purchase.Number, vm.SuccessMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_abre_correccion_fiscal_sin_permiso_y_cancelar_limpia_el_formulario()
    {
        var requests = new List<HttpRequestMessage>();
        var purchase = DraftPurchase() with { Status = "Confirmed" };
        var api = CreateApi(["purchases.documents.read"], requests,
            request => PurchasePage(request, purchase), out var session);
        var vm = new PurchasesViewModel(new PurchasesApi(api), new InventoryApi(api), session);
        await WaitForIdleAsync(vm);

        vm.OpenFiscalCorrectionCommand.Execute(purchase);
        Assert.Null(vm.CompletingFiscalPurchase);

        var writableApi = CreateApi(["purchases.documents.read", "purchases.documents.register"], requests,
            request => PurchasePage(request, purchase), out var writableSession);
        var writableVm = new PurchasesViewModel(new PurchasesApi(writableApi), new InventoryApi(writableApi), writableSession);
        await WaitForIdleAsync(writableVm);
        writableVm.OpenFiscalCorrectionCommand.Execute(Assert.Single(writableVm.Purchases));
        Assert.Equal(purchase.Id, writableVm.CompletingFiscalPurchase!.Id);
        writableVm.FiscalCorrectionForm.DocumentType = "01";
        writableVm.CancelFiscalCorrectionCommand.Execute(null);

        Assert.Null(writableVm.CompletingFiscalPurchase);
        Assert.Null(writableVm.FiscalCorrectionForm.DocumentType);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Conserva_el_borrador_si_la_confirmacion_falla_o_el_usuario_solo_consulta(bool canRegister)
    {
        var requests = new List<HttpRequestMessage>();
        var draft = DraftPurchase();
        string[] permissions = canRegister
            ? ["purchases.documents.read", "purchases.documents.register"]
            : ["purchases.documents.read"];
        var api = CreateApi(permissions, requests, request =>
            request.Method == HttpMethod.Post
                ? Json(HttpStatusCode.UnprocessableEntity, """{"detail":"Cuenta de Caja no disponible."}""")
                : PurchasePage(request, draft), out var session);
        var vm = new PurchasesViewModel(new PurchasesApi(api), new InventoryApi(api), session);
        await WaitForIdleAsync(vm);

        vm.AskConfirmationCommand.Execute(Assert.Single(vm.Purchases));
        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.True(Assert.Single(vm.Purchases).IsDraft);
        Assert.Null(vm.SuccessMessage);
        Assert.Equal(canRegister ? "Cuenta de Caja no disponible." : null, vm.ErrorMessage);
        Assert.Equal(canRegister ? 1 : 0, requests.Count(request => request.Method == HttpMethod.Post));
    }

    private static PurchaseItem DraftPurchase() =>
        new(Guid.NewGuid(), "C-001", Guid.NewGuid(), "Proveedor", new DateOnly(2026, 11, 26),
            Guid.NewGuid(), "Draft", 30m, null, null,
            [new PurchaseLineItem(Guid.NewGuid(), Guid.NewGuid(), "CUAD", "Cuaderno", "UND", 10m, 3m, 30m)]);

    private static HttpResponseMessage PurchasePage(HttpRequestMessage request, PurchaseItem draft) =>
        Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath == "/api/v1/purchases"
            ? JsonSerializer.Serialize(new { items = new[] { draft }, totalCount = 1, page = 1, pageSize = 20 })
            : Page);

    [Fact]
    public async Task Busca_por_API_y_esconde_edicion_sin_permiso_de_escritura()
    {
        var requests = new List<HttpRequestMessage>();
        var vm = CreateViewModel(["purchases.suppliers.read"], requests, request =>
            Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("identification-types", StringComparison.Ordinal)
                ? IdentificationTypes
                : Page));
        await WaitForIdleAsync(vm);

        vm.Search = "ruc 123";
        await vm.SearchNowCommand.ExecuteAsync(null);

        Assert.False(vm.CanWrite);
        Assert.Contains(requests, request => request.RequestUri!.PathAndQuery.Contains("search=ruc%20123", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Guarda_solo_datos_editables_sin_enviar_tenant_ni_auditoria()
    {
        string? body = null;
        var requests = new List<HttpRequestMessage>();
        var vm = CreateViewModel(["purchases.suppliers.read", "purchases.suppliers.write"], requests, request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return Json(HttpStatusCode.Created, Created);
            }

            return Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("identification-types", StringComparison.Ordinal)
                ? IdentificationTypes
                : Page);
        });
        await WaitForIdleAsync(vm);
        requests.Clear();

        vm.SelectedIdentificationType = vm.IdentificationTypes.Single(option => option.SriCode == "06");
        vm.IdentificationNumber = "1790012345001";
        vm.Name = "Proveedor";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.NotNull(body);
        Assert.Contains("\"identificationType\":\"06\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("tenantId", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("createdAtUtc", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("isActive", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(requests, request => request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/v1/suppliers");
    }

    [Fact]
    public async Task Editar_proveedor_envia_put_y_reinicia_el_formulario()
    {
        var requests = new List<HttpRequestMessage>();
        var supplier = new SupplierItem(Guid.NewGuid(), "06", "AB123", "Proveedor inicial",
            "inicial@example.test", "123", "Quito", true);
        var updated = supplier with { Name = "Proveedor actualizado" };
        var vm = CreateViewModel(["purchases.suppliers.read", "purchases.suppliers.write"], requests, request =>
            request.Method == HttpMethod.Put
                ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(updated))
                : SupplierPage(request, supplier));
        await WaitForIdleAsync(vm);

        vm.EditCommand.Execute(Assert.Single(vm.Suppliers));
        Assert.Equal("06", vm.IdentificationType);
        Assert.Equal(supplier.IdentificationNumber, vm.IdentificationNumber);
        Assert.Equal(supplier.Email, vm.Email);
        Assert.Equal(supplier.Phone, vm.Phone);
        Assert.Equal(supplier.Address, vm.Address);
        vm.Name = updated.Name;
        await vm.SaveCommand.ExecuteAsync(null);

        var put = Assert.Single(requests, request => request.Method == HttpMethod.Put);
        Assert.Equal($"/api/v1/suppliers/{supplier.Id}", put.RequestUri!.AbsolutePath);
        using var payload = JsonDocument.Parse(await put.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(updated.Name, payload.RootElement.GetProperty("name").GetString());
        Assert.Null(vm.Editing);
        Assert.Empty(vm.Name);
        Assert.Contains(updated.Name, vm.SuccessMessage);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task Validacion_del_servidor_muestra_errores_por_campo_y_conserva_la_edicion()
    {
        var requests = new List<HttpRequestMessage>();
        var supplier = new SupplierItem(Guid.NewGuid(), "06", "AB123", "Proveedor", null, null, null, true);
        var vm = CreateViewModel(["purchases.suppliers.write"], requests, request =>
            request.Method == HttpMethod.Put
                ? Json(HttpStatusCode.BadRequest, """
                    {"errors":{"identificationType":["Tipo inválido"],"IDENTIFICATIONNUMBER":["Número inválido"],
                    "Name":["Nombre requerido"],"email":["Correo inválido"]}}
                    """)
                : SupplierPage(request, supplier));
        await WaitForIdleAsync(vm);
        vm.EditCommand.Execute(Assert.Single(vm.Suppliers));
        vm.Name = "";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Tipo inválido", vm.IdentificationTypeError);
        Assert.Equal("Número inválido", vm.IdentificationNumberError);
        Assert.Equal("Nombre requerido", vm.NameError);
        Assert.Equal("Correo inválido", vm.EmailError);
        Assert.Equal(supplier.Id, vm.Editing?.Id);
        Assert.Null(vm.SuccessMessage);
        vm.NewSupplierCommand.Execute(null);
        Assert.Null(vm.Editing);
        Assert.Null(vm.NameError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Confirmar_estado_envia_patch_y_cancelar_no_modifica_al_proveedor(bool isActive)
    {
        var requests = new List<HttpRequestMessage>();
        var supplier = new SupplierItem(Guid.NewGuid(), "06", "AB123", "Proveedor", null, null, null, isActive);
        var vm = CreateViewModel(["purchases.suppliers.write"], requests, request =>
            request.Method == HttpMethod.Patch
                ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(supplier with { IsActive = !isActive }))
                : SupplierPage(request, supplier));
        await WaitForIdleAsync(vm);
        var row = Assert.Single(vm.Suppliers);

        vm.AskToggleCommand.Execute(row);
        vm.CancelToggleCommand.Execute(null);
        await vm.ConfirmToggleCommand.ExecuteAsync(null);
        Assert.DoesNotContain(requests, request => request.Method == HttpMethod.Patch);
        vm.AskToggleCommand.Execute(row);
        await vm.ConfirmToggleCommand.ExecuteAsync(null);

        var patch = Assert.Single(requests, request => request.Method == HttpMethod.Patch);
        Assert.Equal($"/api/v1/suppliers/{supplier.Id}/status", patch.RequestUri!.AbsolutePath);
        using var payload = JsonDocument.Parse(await patch.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(!isActive, payload.RootElement.GetProperty("isActive").GetBoolean());
        Assert.Null(vm.PendingToggle);
        Assert.Equal(isActive ? "Proveedor Proveedor desactivado." : "Proveedor Proveedor activado.", vm.SuccessMessage);
    }

    [Fact]
    public async Task Proveedores_pagina_la_lista_y_permite_incluir_inactivos()
    {
        var requests = new List<HttpRequestMessage>();
        var supplier = new SupplierItem(Guid.NewGuid(), "06", "AB123", "Proveedor", null, null, null, true);
        var vm = CreateViewModel(["purchases.suppliers.read"], requests, request => SupplierPage(request, supplier));
        await WaitForIdleAsync(vm);
        Assert.True(vm.CanGoNext);
        Assert.Contains("isActive=true", requests[0].RequestUri!.Query, StringComparison.Ordinal);

        vm.IncludeInactive = true;
        await vm.NextPageCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Page);
        Assert.True(vm.CanGoPrevious);
        Assert.False(vm.CanGoNext);
        var list = requests.Last(request => request.RequestUri!.AbsolutePath == "/api/v1/suppliers");
        Assert.Contains("page=2", list.RequestUri!.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("isActive", list.RequestUri.Query, StringComparison.Ordinal);
        await vm.PreviousPageCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Page);
        vm.Search = "Proveedor";
        vm.ClearSearchCommand.Execute(null);
        Assert.Null(vm.Search);
    }

    private static HttpResponseMessage SupplierPage(HttpRequestMessage request, SupplierItem supplier) =>
        Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath.EndsWith("identification-types", StringComparison.Ordinal)
            ? IdentificationTypes
            : JsonSerializer.Serialize(new { items = new[] { supplier }, totalCount = 21, page = 1, pageSize = 20 }));

    [Fact]
    public async Task Reintentar_pago_conserva_la_clave_y_actualiza_el_saldo()
    {
        var requests = new List<HttpRequestMessage>();
        var document = new PayableDocument(Guid.NewGuid(), "C-100", Guid.NewGuid(), "Proveedor",
            new DateOnly(2032, 3, 1), new DateOnly(2032, 3, 31), 100m, 100m);
        var balance = 100m;
        var attempts = 0;
        var bank = new PurchaseBankAccount(Guid.NewGuid(), "Banco", "0012", true);
        var api = CreateApi(["purchases.documents.read", "treasury.payments.register"], requests, request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                attempts++;
                if (attempts == 1)
                    return Json(HttpStatusCode.ServiceUnavailable, """{"detail":"Respuesta interrumpida."}""");
                var amount = attempts == 2 ? 40m : 60m;
                balance -= amount;
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new PurchasePayment(Guid.NewGuid(),
                    document.Id, document.PurchaseDate, amount, balance, Guid.NewGuid())));
            }

            if (request.RequestUri!.AbsolutePath == "/api/v1/purchase-bank-accounts")
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new[] { bank }));

            return request.RequestUri.AbsolutePath.EndsWith("/suppliers", StringComparison.Ordinal)
                ? PayablesPage(balance, new SupplierBalance(document.SupplierId, document.SupplierName, balance, 1))
                : PayablesPage(balance, document with { Balance = balance });
        }, out var session);
        var vm = new PayablesViewModel(new PurchasesApi(api), session);
        await WaitForIdleAsync(vm);
        await vm.FilterBySupplierCommand.ExecuteAsync(Assert.Single(vm.Suppliers));
        Assert.Contains(requests, request => request.RequestUri!.Query.Contains($"supplierId={document.SupplierId:D}", StringComparison.Ordinal));

        vm.BeginPaymentCommand.Execute(Assert.Single(vm.Documents));
        vm.AmountText = "101";
        await vm.SubmitPaymentCommand.ExecuteAsync(null);
        Assert.Equal(0, attempts);
        vm.AmountText = "40";
        vm.PaymentDate = document.PurchaseDate.AddDays(-1).ToDateTime(TimeOnly.MinValue);
        await vm.SubmitPaymentCommand.ExecuteAsync(null);
        Assert.Equal(0, attempts);
        vm.PaymentDate = document.PurchaseDate.ToDateTime(TimeOnly.MinValue);
        vm.IsBankTransfer = true;
        await WaitForIdleAsync(vm);
        Assert.Equal(bank, vm.SelectedBank);
        await vm.SubmitPaymentCommand.ExecuteAsync(null);
        Assert.Equal(0, attempts);
        vm.PaymentReference = " TR-001 ";
        await vm.SubmitPaymentCommand.ExecuteAsync(null);
        Assert.Equal("Respuesta interrumpida.", vm.ErrorMessage);
        Assert.False(vm.CanEditPayment);
        Assert.Equal("Reintentar pago", vm.PaymentActionLabel);
        vm.CancelPaymentCommand.Execute(null);
        Assert.NotNull(vm.Paying);
        await vm.SubmitPaymentCommand.ExecuteAsync(null);
        Assert.Equal(60m, Assert.Single(vm.Suppliers).Balance);
        Assert.Equal(60m, Assert.Single(vm.Documents).Balance);
        Assert.Null(vm.Paying);

        vm.BeginPaymentCommand.Execute(Assert.Single(vm.Documents));
        await vm.SubmitPaymentCommand.ExecuteAsync(null);
        Assert.Empty(vm.Suppliers);
        Assert.Empty(vm.Documents);
        Assert.NotNull(vm.SuccessMessage);
        var posts = requests.Where(request => request.Method == HttpMethod.Post).ToArray();
        Assert.Equal(3, posts.Length);
        Assert.All(posts, request =>
        {
            Assert.Equal($"/api/v1/purchase-payables/documents/{document.Id:D}/payments", request.RequestUri!.AbsolutePath);
            Assert.Equal(session.TenantId.ToString(), Assert.Single(request.Headers.GetValues(SessionHeadersHandler.TenantHeader)));
        });
        var ct = TestContext.Current.CancellationToken;
        var firstBody = await posts[0].Content!.ReadAsStringAsync(ct);
        Assert.Equal(firstBody, await posts[1].Content!.ReadAsStringAsync(ct));
        using var first = JsonDocument.Parse(firstBody);
        using var second = JsonDocument.Parse(await posts[2].Content!.ReadAsStringAsync(ct));
        Assert.Equal(40m, first.RootElement.GetProperty("amount").GetDecimal());
        Assert.Equal("2032-03-01", first.RootElement.GetProperty("paymentDate").GetString());
        Assert.Equal("BankTransfer", first.RootElement.GetProperty("method").GetString());
        Assert.Equal(bank.Id, first.RootElement.GetProperty("bankAccountId").GetGuid());
        Assert.Equal("TR-001", first.RootElement.GetProperty("reference").GetString());
        Assert.Equal(60m, second.RootElement.GetProperty("amount").GetDecimal());
        Assert.NotEqual(first.RootElement.GetProperty("idempotencyKey").GetGuid(), second.RootElement.GetProperty("idempotencyKey").GetGuid());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rechazo_confirmado_libera_el_formulario_y_la_consulta_no_permite_pagar(bool canPay)
    {
        var requests = new List<HttpRequestMessage>();
        var document = new PayableDocument(Guid.NewGuid(), "C-25", Guid.NewGuid(), "Proveedor",
            new DateOnly(2032, 3, 1), new DateOnly(2032, 3, 31), 25m, 25m);
        string[] permissions = canPay ? ["purchases.documents.read", "treasury.payments.register"] : ["purchases.documents.read"];
        var api = CreateApi(permissions, requests, request =>
            request.Method == HttpMethod.Post
                ? Json(HttpStatusCode.UnprocessableEntity, """{"detail":"Período contable cerrado."}""")
                : request.RequestUri!.AbsolutePath.EndsWith("/documents", StringComparison.Ordinal)
                    ? PayablesPage(25m, document)
                    : Json(HttpStatusCode.OK, Page), out var session);
        var vm = new PayablesViewModel(new PurchasesApi(api), session);
        await WaitForIdleAsync(vm);

        vm.BeginPaymentCommand.Execute(Assert.Single(vm.Documents));
        await vm.SubmitPaymentCommand.ExecuteAsync(null);
        Assert.True(vm.CanEditPayment);
        Assert.Equal(canPay ? "Período contable cerrado." : null, vm.ErrorMessage);
        Assert.Equal(canPay ? 1 : 0, requests.Count(request => request.Method == HttpMethod.Post));
        Assert.Equal(25m, Assert.Single(vm.Documents).Balance);
        vm.CancelPaymentCommand.Execute(null);
        Assert.Null(vm.Paying);
    }

    [Fact]
    public async Task Cuentas_por_pagar_pagina_ambas_listas_y_vuelve_a_una_pagina_valida_al_actualizar()
    {
        var requests = new List<HttpRequestMessage>();
        var total = 21;
        var api = CreateApi(["purchases.documents.read"], requests, _ =>
            Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { items = Array.Empty<object>(), totalCount = total, page = 1, pageSize = 20 })),
            out var session);
        var vm = new PayablesViewModel(new PurchasesApi(api), session);
        await WaitForIdleAsync(vm);

        Assert.True(vm.HasNextSupplierPage);
        Assert.True(vm.HasNextDocumentPage);
        await vm.NextSuppliersCommand.ExecuteAsync(null);
        await vm.NextDocumentsCommand.ExecuteAsync(null);
        Assert.True(vm.HasPreviousSupplierPage);
        Assert.True(vm.HasPreviousDocumentPage);
        Assert.Equal(2, vm.SupplierPage);
        Assert.Equal(2, vm.DocumentPage);
        Assert.Contains(requests, request => request.RequestUri!.PathAndQuery.Contains("/suppliers?page=2", StringComparison.Ordinal));
        Assert.Contains(requests, request => request.RequestUri!.PathAndQuery.Contains("/documents?page=2", StringComparison.Ordinal));
        await vm.PreviousSuppliersCommand.ExecuteAsync(null);
        await vm.PreviousDocumentsCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.SupplierPage);
        Assert.Equal(1, vm.DocumentPage);
        await vm.NextSuppliersCommand.ExecuteAsync(null);
        await vm.NextDocumentsCommand.ExecuteAsync(null);

        total = 0;
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.SupplierPage);
        Assert.Equal(1, vm.DocumentPage);
        Assert.False(vm.HasNextSupplierPage);
        Assert.False(vm.HasNextDocumentPage);
    }

    [Fact]
    public async Task Abre_el_estado_de_cuenta_de_un_proveedor_liquidado_y_aplica_el_corte()
    {
        var requests = new List<HttpRequestMessage>();
        var supplier = new SupplierBalance(Guid.NewGuid(), "Proveedor liquidado", 0m, 0);
        var cutoff = new DateOnly(2032, 3, 31);
        var statement = new SupplierStatement(supplier.SupplierId, supplier.SupplierName, cutoff, 100m, 100m, 0m,
            new PayablesAging(0m, 0m, 0m, 0m, 0m), new PagedResult<SupplierStatementDocument>([], 0, 1, 20));
        var api = CreateApi(["purchases.documents.read"], requests, request =>
            request.RequestUri!.AbsolutePath.EndsWith("/statement", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(statement))
                : request.RequestUri.AbsolutePath.EndsWith("/suppliers", StringComparison.Ordinal)
                    ? PayablesPage(1m, supplier)
                    : Json(HttpStatusCode.OK, Page), out var session);
        var vm = new PayablesViewModel(new PurchasesApi(api), session);
        await WaitForIdleAsync(vm);
        Assert.Contains(requests, request => request.RequestUri!.Query.Contains("includeSettled=true", StringComparison.Ordinal));

        await vm.OpenStatementCommand.ExecuteAsync(Assert.Single(vm.Suppliers));
        Assert.Equal(100m, vm.Statement?.TotalPaid);
        Assert.Equal(0m, vm.Statement?.Outstanding);
        vm.StatementDate = cutoff.ToDateTime(TimeOnly.MinValue);
        await vm.RefreshStatementCommand.ExecuteAsync(null);
        Assert.Contains("asOf=2032-03-31", requests[^1].RequestUri!.Query, StringComparison.Ordinal);
        vm.CloseStatementCommand.Execute(null);
        Assert.Null(vm.Statement);
    }

    [Fact]
    public async Task Tesoreria_previsualiza_importa_y_concilia_con_el_contexto_activo()
    {
        const string csv = "date,reference,amount,description\n2032-03-01,TR-001,-40,Pago";
        var requests = new List<HttpRequestMessage>();
        var bank = new PurchaseBankAccount(Guid.NewGuid(), "Banco", "0012", true);
        var date = new DateOnly(2032, 3, 1);
        var movement = new BankMovement(Guid.NewGuid(), date, "TR-001", -40m, "Pago", null, null);
        var payment = new PendingBankPayment(Guid.NewGuid(), Guid.NewGuid(), "C-001", "Proveedor", date, 40m, "TR-001");
        var imported = false;
        var matched = false;
        var api = CreateApi(["treasury.banks.manage"], requests, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/preview", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new StatementPreview(1,
                    [new StatementRow(2, date, "TR-001", -40m, "Pago")], [])));
            if (path.EndsWith("/import", StringComparison.Ordinal))
            {
                imported = true;
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new StatementImport(1, 0)));
            }
            if (path.EndsWith("/match", StringComparison.Ordinal))
            {
                matched = true;
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(movement with { PurchasePaymentId = payment.Id }));
            }
            if (path.EndsWith("/movements", StringComparison.Ordinal))
                return PayablesPage(imported && !matched ? 1m : 0m, movement);
            if (path.EndsWith("/payments", StringComparison.Ordinal))
                return PayablesPage(matched ? 0m : 1m, payment);
            if (path.EndsWith("/account-balances", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new[] { new TreasuryAccountBalance(bank.Id, bank.Name, "1.01", -40m) }));
            if (path.EndsWith("/summary", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new BankReconciliationSummary(
                    date, date.AddDays(30), "1.01", 0m, -40m, -40m, -45m, -5m, 1, 1)));
            return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new[] { bank }));
        }, out var session);
        var vm = new BankTreasuryViewModel(new BankTreasuryApi(api));
        await WaitForIdleAsync(vm);

        await vm.ImportCommand.ExecuteAsync(null);
        Assert.False(imported);
        await vm.PreviewFileAsync("extracto.csv", csv);
        Assert.True(vm.CanImport);
        Assert.Equal("extracto.csv", vm.FileName);
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Null(vm.Preview);
        var selectedMovement = Assert.Single(vm.Movements!.Items);
        vm.SelectedMovement = selectedMovement;
        Assert.True(vm.CanSuggest);
        await vm.SuggestPaymentsCommand.ExecuteAsync(null);
        Assert.True(vm.ShowingSuggestions);
        Assert.Contains(requests, request => request.RequestUri!.Query.Contains(
            $"movementId={selectedMovement.Id:D}", StringComparison.Ordinal));
        await vm.ShowAllPaymentsCommand.ExecuteAsync(null);
        Assert.False(vm.ShowingSuggestions);
        Assert.DoesNotContain("movementId", requests[^1].RequestUri!.Query, StringComparison.Ordinal);
        await vm.SuggestPaymentsCommand.ExecuteAsync(null);
        vm.SelectedPayment = Assert.Single(vm.Payments!.Items);
        await vm.MatchCommand.ExecuteAsync(null);
        Assert.True(matched);
        Assert.Empty(vm.Movements.Items);
        Assert.Empty(vm.Payments.Items);
        Assert.False(vm.ShowingSuggestions);
        var posts = requests.Where(request => request.Method == HttpMethod.Post).ToArray();
        Assert.Equal(3, posts.Length);
        Assert.All(posts, request => Assert.Equal(session.TenantId.ToString(),
            Assert.Single(request.Headers.GetValues(SessionHeadersHandler.TenantHeader))));
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(await posts[0].Content!.ReadAsStringAsync(ct), await posts[1].Content!.ReadAsStringAsync(ct));
        using var match = JsonDocument.Parse(await posts[2].Content!.ReadAsStringAsync(ct));
        Assert.Equal(payment.Id, match.RootElement.GetProperty("paymentId").GetGuid());
        vm.PeriodFrom = date.AddDays(1).ToDateTime(TimeOnly.MinValue);
        vm.PeriodTo = date.ToDateTime(TimeOnly.MinValue);
        await vm.ApplyPeriodCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Null(vm.Summary);
        vm.PeriodFrom = date.ToDateTime(TimeOnly.MinValue);
        vm.PeriodTo = date.AddDays(30).ToDateTime(TimeOnly.MinValue);
        await vm.ApplyPeriodCommand.ExecuteAsync(null);
        Assert.Equal(-5m, vm.Summary?.Difference);
        Assert.Equal(-40m, Assert.Single(vm.AccountBalances!).ClosingBalance);
        Assert.Contains(requests, request => request.RequestUri!.AbsolutePath.EndsWith("/movements", StringComparison.Ordinal)
            && request.RequestUri.Query.Contains("from=2032-03-01&to=2032-03-31", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tesoreria_valida_la_configuracion_y_bloquea_la_importacion_con_filas_invalidas()
    {
        var requests = new List<HttpRequestMessage>();
        var bank = new PurchaseBankAccount(Guid.NewGuid(), "Banco de prueba", "0012", true);
        var api = CreateApi(["treasury.banks.manage"], requests, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/api/v1/purchase-bank-accounts")
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(bank));
            if (path.EndsWith("/preview", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new StatementPreview(2,
                    [new StatementRow(2, new DateOnly(2032, 3, 1), "TR-001", -40m, "Pago")],
                    [new StatementIssue(3, "bank_statement_row_invalid", "Fila inválida.")])));
            return Json(HttpStatusCode.OK, path.EndsWith("/movements", StringComparison.Ordinal)
                || path.EndsWith("/payments", StringComparison.Ordinal) ? Page : "[]");
        }, out _);
        var vm = new BankTreasuryViewModel(new BankTreasuryApi(api));
        await WaitForIdleAsync(vm);

        await vm.CreateBankCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ErrorMessage);
        vm.BankName = bank.Name;
        vm.LastFour = bank.LastFour;
        vm.LedgerCode = "1.01.02";
        await vm.CreateBankCommand.ExecuteAsync(null);
        Assert.Equal(bank, vm.SelectedBank);
        Assert.Empty(vm.LedgerCode);

        await vm.PreviewFileAsync("muy-grande.csv", new string('a', 256_001));
        Assert.Null(vm.Preview);
        Assert.Contains("256 000", vm.ErrorMessage, StringComparison.Ordinal);
        await vm.PreviewFileAsync("extracto.csv", "extracto con errores");
        Assert.NotNull(vm.Preview);
        Assert.False(vm.CanImport);
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.DoesNotContain(requests, request => request.RequestUri!.AbsolutePath.EndsWith("/import", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tesoreria_descarta_con_motivo_y_muestra_la_partida_en_su_propio_estado()
    {
        var requests = new List<HttpRequestMessage>();
        var bank = new PurchaseBankAccount(Guid.NewGuid(), "Banco", "0012", true);
        var movement = new BankMovement(Guid.NewGuid(), new DateOnly(2032, 3, 1), "TR-02", -20m, "Pago", null, null);
        var discarded = movement with
        {
            DiscardReason = "Operación ajena",
            DiscardedAtUtc = new DateTimeOffset(2032, 3, 2, 0, 0, 0, TimeSpan.Zero),
        };
        var saved = false;
        var api = CreateApi(["treasury.banks.manage"], requests, request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/discard", StringComparison.Ordinal))
            {
                saved = true;
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(discarded));
            }
            if (uri.AbsolutePath.EndsWith("/movements", StringComparison.Ordinal))
            {
                var showDiscarded = uri.Query.Contains("discarded=true", StringComparison.Ordinal);
                return PayablesPage(showDiscarded == saved ? 1m : 0m, showDiscarded ? discarded : movement);
            }
            return Json(HttpStatusCode.OK, uri.AbsolutePath.EndsWith("/payments", StringComparison.Ordinal)
                ? Page : JsonSerializer.Serialize(new[] { bank }));
        }, out _);
        var vm = new BankTreasuryViewModel(new BankTreasuryApi(api));
        await WaitForIdleAsync(vm);
        vm.SelectedMovement = Assert.Single(vm.Movements!.Items);
        Assert.True(vm.CanDiscard);
        await vm.DiscardCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ErrorMessage);
        Assert.False(saved);

        vm.DiscardReason = $" {discarded.DiscardReason} ";
        await vm.DiscardCommand.ExecuteAsync(null);
        Assert.True(saved);
        Assert.Empty(vm.Movements.Items);
        Assert.Empty(vm.DiscardReason);
        var discardRequest = Assert.Single(requests, request => request.Method == HttpMethod.Post);
        Assert.EndsWith($"/movements/{movement.Id:D}/discard", discardRequest.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        using var payload = JsonDocument.Parse(await discardRequest.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(discarded.DiscardReason, payload.RootElement.GetProperty("reason").GetString());

        vm.MovementStatus = "Descartadas";
        await WaitForIdleAsync(vm);
        vm.SelectedMovement = Assert.Single(vm.Movements!.Items);
        Assert.Equal(discarded, vm.SelectedMovement);
        Assert.False(vm.CanDiscard);
        Assert.False(vm.CanSuggest);
    }

    [Fact]
    public async Task Tesoreria_busca_y_concilia_una_linea_de_asiento_para_un_ingreso()
    {
        var requests = new List<HttpRequestMessage>();
        var bank = new PurchaseBankAccount(Guid.NewGuid(), "Banco", "0012", true);
        var date = new DateOnly(2032, 3, 1);
        var movement = new BankMovement(Guid.NewGuid(), date, "DEP-03", 20m, "Depósito", null, null);
        var line = new BankJournalCandidate(Guid.NewGuid(), 2, date, 20m, "Depósito DEP-03", null, "accounting", "manual", Guid.NewGuid());
        var reconciled = movement with
        {
            JournalEntryId = line.JournalEntryId,
            JournalLineNumber = line.LineNumber,
            ReconciledAtUtc = new DateTimeOffset(2032, 3, 1, 12, 0, 0, TimeSpan.Zero),
        };
        var matched = false;
        var api = CreateApi(["treasury.banks.manage"], requests, request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/journal-candidates", StringComparison.Ordinal))
                return PayablesPage(1m, line);
            if (uri.AbsolutePath.EndsWith("/match-journal-line", StringComparison.Ordinal))
            {
                matched = true;
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(reconciled));
            }
            if (uri.AbsolutePath.EndsWith("/movements", StringComparison.Ordinal))
            {
                var showReconciled = uri.Query.Contains("reconciled=true", StringComparison.Ordinal);
                return PayablesPage(showReconciled == matched ? 1m : 0m, showReconciled ? reconciled : movement);
            }
            return Json(HttpStatusCode.OK, uri.AbsolutePath.EndsWith("/payments", StringComparison.Ordinal)
                ? Page : JsonSerializer.Serialize(new[] { bank }));
        }, out _);
        var vm = new BankTreasuryViewModel(new BankTreasuryApi(api));
        await WaitForIdleAsync(vm);
        vm.SelectedMovement = Assert.Single(vm.Movements!.Items);
        await vm.SearchJournalCommand.ExecuteAsync(null);
        vm.SelectedJournalLine = Assert.Single(vm.JournalCandidates!.Items);
        Assert.Equal(line, vm.SelectedJournalLine);
        vm.SelectedMovement = null;
        Assert.Null(vm.SelectedJournalLine);
        Assert.Null(vm.JournalCandidates);
        await vm.MatchJournalCommand.ExecuteAsync(null);
        Assert.False(matched);

        vm.SelectedMovement = movement;
        await vm.SearchJournalCommand.ExecuteAsync(null);
        vm.SelectedJournalLine = Assert.Single(vm.JournalCandidates!.Items);
        await vm.MatchJournalCommand.ExecuteAsync(null);
        Assert.True(matched);
        Assert.Empty(vm.Movements.Items);
        var match = Assert.Single(requests, request => request.Method == HttpMethod.Post);
        Assert.EndsWith($"/movements/{movement.Id:D}/match-journal-line", match.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        using var payload = JsonDocument.Parse(await match.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(line.JournalEntryId, payload.RootElement.GetProperty("journalEntryId").GetGuid());
        Assert.Equal(line.LineNumber, payload.RootElement.GetProperty("lineNumber").GetInt32());

        vm.MovementStatus = "Conciliadas";
        await WaitForIdleAsync(vm);
        Assert.Equal(reconciled, Assert.Single(vm.Movements!.Items));
    }

    [Fact]
    public async Task Tesoreria_concilia_un_ingreso_con_el_cobro_seleccionado()
    {
        var requests = new List<HttpRequestMessage>();
        var bank = new PurchaseBankAccount(Guid.NewGuid(), "Banco", "0012", true);
        var date = new DateOnly(2032, 3, 1);
        var movement = new BankMovement(Guid.NewGuid(), date, "DEP-04", 20m, "Depósito", null, null);
        var collection = new BankCollectionCandidate(Guid.NewGuid(), bank.Id, Guid.NewGuid(), date, movement.Amount, movement.Reference);
        var reconciled = movement with { CollectionId = collection.Id, JournalEntryId = collection.JournalEntryId, JournalLineNumber = 1 };
        var matched = false;
        var api = CreateApi(["treasury.banks.manage"], requests, request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/collection-candidates", StringComparison.Ordinal))
                return PayablesPage(1m, collection);
            if (uri.AbsolutePath.EndsWith("/match-collection", StringComparison.Ordinal))
            {
                matched = true;
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(reconciled));
            }
            if (uri.AbsolutePath.EndsWith("/movements", StringComparison.Ordinal))
            {
                var showReconciled = uri.Query.Contains("reconciled=true", StringComparison.Ordinal);
                return PayablesPage(showReconciled == matched ? 1m : 0m, showReconciled ? reconciled : movement);
            }
            return Json(HttpStatusCode.OK, uri.AbsolutePath.EndsWith("/payments", StringComparison.Ordinal)
                ? Page : JsonSerializer.Serialize(new[] { bank }));
        }, out _);
        var vm = new BankTreasuryViewModel(new BankTreasuryApi(api));
        await WaitForIdleAsync(vm);
        vm.SelectedMovement = movement with { Amount = -20m };
        await vm.SearchCollectionsCommand.ExecuteAsync(null);
        Assert.Null(vm.CollectionCandidates);
        vm.SelectedMovement = movement;
        await vm.SearchCollectionsCommand.ExecuteAsync(null);
        vm.SelectedCollection = Assert.Single(vm.CollectionCandidates!.Items);
        await vm.MatchCollectionCommand.ExecuteAsync(null);
        Assert.True(matched);
        Assert.Null(vm.SelectedCollection);
        var match = Assert.Single(requests, request => request.Method == HttpMethod.Post);
        Assert.EndsWith($"/movements/{movement.Id:D}/match-collection", match.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        using var payload = JsonDocument.Parse(await match.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(collection.Id, payload.RootElement.GetProperty("collectionId").GetGuid());

        vm.MovementStatus = "Conciliadas";
        await WaitForIdleAsync(vm);
        Assert.Equal(reconciled, Assert.Single(vm.Movements!.Items));
    }

    private static HttpResponseMessage PayablesPage<T>(decimal balance, T item) =>
        Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
        {
            items = balance > 0 ? new[] { item } : [],
            totalCount = balance > 0 ? 1 : 0,
            page = 1,
            pageSize = 20,
        }));

    private static SuppliersViewModel CreateViewModel(
        IReadOnlyList<string> permissions,
        List<HttpRequestMessage> requests,
        Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var api = CreateApi(permissions, requests, responder, out var session);
        return new SuppliersViewModel(new PurchasesApi(api), session);
    }

    private static ErpApiClient CreateApi(
        IReadOnlyList<string> permissions,
        List<HttpRequestMessage> requests,
        Func<HttpRequestMessage, HttpResponseMessage> responder,
        out SessionState session)
    {
        session = new SessionState();
        session.SignIn("user@example.test");
        session.SelectTenant(Guid.NewGuid(), "Tenant");
        session.SetTenantDetails(permissions, ["purchases"]);
        var handler = new SessionHeadersHandler(session)
        {
            InnerHandler = new StubHandler(request =>
            {
                requests.Add(request);
                return responder(request);
            })
        };
        return new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
    }

    private static async Task WaitForIdleAsync(ERP.Frontend.Shared.Mvvm.ViewModelBase vm)
    {
        for (var i = 0; i < 100 && vm.IsBusy; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
