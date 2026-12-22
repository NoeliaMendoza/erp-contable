using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ERP.BuildingBlocks.Paging;
using ERP.DbMigrator;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Dtos;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Purchases.Dtos;
using ERP.Modules.Reporting.Services;
using Npgsql;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed partial class PurchasesApiTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("supplierId")]
    [InlineData("lines")]
    [InlineData("productId")]
    [InlineData("quantity")]
    [InlineData("unitCost")]
    public async Task Registrar_exige_todos_los_campos_obligatorios_del_json(string missing)
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var line = new JsonObject
        {
            ["productId"] = Guid.NewGuid(),
            ["quantity"] = 10m,
            ["unitCost"] = 3m,
        };
        var request = new JsonObject
        {
            ["supplierId"] = Guid.NewGuid(),
            ["lines"] = new JsonArray(line),
        };
        Assert.True(request.Remove(missing) || line.Remove(missing));

        using var response = await andina.PostAsJsonAsync("/api/v1/purchases", request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>(Ct);
        var jsonPath = missing is "supplierId" or "lines" ? "$" : "$.lines[0]";
        var errors = Assert.IsType<JsonArray>(problem?["errors"]?[jsonPath]);
        Assert.Contains(missing, Assert.Single(errors)!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Registrar_una_compra_con_una_linea_nula_responde_400()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);

        using var response = await andina.PostAsJsonAsync("/api/v1/purchases",
            new { supplierId = Guid.NewGuid(), lines = new object?[] { null } }, ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Registra_y_consulta_el_borrador_solo_en_la_empresa_activa()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var products = await andina.GetFromJsonAsync<PagedResult<ProductResponse>>("/api/v1/products?search=CUAD-001", ct);
        var notebook = Assert.Single(products!.Items, product => product.Sku == "CUAD-001");
        using var supplierResponse = await andina.PostAsJsonAsync("/api/v1/suppliers",
            new SaveSupplierRequest("06", Guid.NewGuid().ToString("N")[..16], "Proveedor de cuadernos", null, null, null), ct);
        Assert.Equal(HttpStatusCode.Created, supplierResponse.StatusCode);
        var supplier = (await supplierResponse.Content.ReadFromJsonAsync<SupplierResponse>(ct))!;

        using var response = await andina.PostAsJsonAsync("/api/v1/purchases",
            new RegisterPurchaseRequest(supplier.Id, null, [new RegisterPurchaseLineRequest(notebook.Id, 10m, 3m)]), ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var purchase = (await response.Content.ReadFromJsonAsync<PurchaseResponse>(ct))!;
        Assert.Equal("Draft", purchase.Status);
        Assert.Matches(@"^C-\d{6}$", purchase.Number);
        Assert.Equal(30m, purchase.TotalCost);
        Assert.Null(purchase.StockMovementId);
        Assert.Null(purchase.JournalEntryId);
        var line = Assert.Single(purchase.Lines);
        Assert.Equal(10m, line.Quantity);
        Assert.Equal(3m, line.UnitCost);

        var path = $"/api/v1/purchases/{purchase.Id}";
        var saved = await andina.GetFromJsonAsync<PurchaseResponse>(path, ct);
        Assert.Equal(purchase.Id, saved!.Id);
        var search = $"/api/v1/purchases?search={Uri.EscapeDataString(purchase.Number)}";
        var ownPage = await andina.GetFromJsonAsync<PagedResult<PurchaseResponse>>(search, ct);
        Assert.Contains(ownPage!.Items, item => item.Id == purchase.Id);
        var otherPage = await pacifico.GetFromJsonAsync<PagedResult<PurchaseResponse>>(search, ct);
        Assert.DoesNotContain(otherPage!.Items, item => item.Id == purchase.Id);
        using var otherResponse = await pacifico.GetAsync(path, ct);
        Assert.Equal(HttpStatusCode.NotFound, otherResponse.StatusCode);
    }

    [Fact]
    public async Task Confirmar_en_paralelo_registra_una_sola_entrada_y_un_solo_asiento()
    {
        await using var api = new ErpApiFactory(db);
        var inventoryCode = $"INV-{Guid.NewGuid():N}"[..24];
        var cashCode = $"CAJA-{Guid.NewGuid():N}"[..24];
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        var purchaseDate = new DateOnly(2066, 9, 10);
        await CreatePeriodAsync(andina, purchaseDate.Year, purchaseDate.Month);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        await CreateAccountAsync(andina, inventoryCode);
        await CreateAccountAsync(andina, cashCode);
        await using var accountMap = await ConfigurePostingAccountsAsync(andina,
            ("Inventory", inventoryCode), ("Cash", cashCode));
        var (purchase, product) = await CreateDraftAsync(andina, purchaseDate);
        var path = $"/api/v1/purchases/{purchase.Id}/confirm";

        using var foreign = await pacifico.PostAsync(path, null, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        var confirmations = await Task.WhenAll(ConfirmAsync(andina, path), ConfirmAsync(andina, path));
        var confirmed = confirmations[0];
        Assert.Equal("Confirmed", confirmed.Status);
        Assert.Equal(30m, confirmed.TotalCost);
        Assert.NotNull(confirmed.StockMovementId);
        Assert.NotNull(confirmed.JournalEntryId);
        Assert.Equal(confirmed.StockMovementId, confirmations[1].StockMovementId);
        Assert.Equal(confirmed.JournalEntryId, confirmations[1].JournalEntryId);
        var retried = await ConfirmAsync(andina, path);
        Assert.Equal(confirmed.StockMovementId, retried.StockMovementId);
        Assert.Equal(confirmed.JournalEntryId, retried.JournalEntryId);
        await AssertReceiptAsync(purchase, product, confirmed, inventoryCode, cashCode);
        var atsUrl = $"/api/v1/reporting/ats/preview?year={confirmed.PurchaseDate.Year}&month={confirmed.PurchaseDate.Month}";
        var preview = (await andina.GetFromJsonAsync<AtsPreviewResponse>(atsUrl, Ct))!;
        Assert.False(preview.CanExport);
        var source = Assert.Single(preview.Documents, row => row.DocumentId == confirmed.Id);
        Assert.Equal(30m, source.Total);
        Assert.Equal("03", source.CounterpartyAtsCode);
        Assert.Null(source.Tax);
        Assert.Contains(source.Issues, issue => issue.Code == "ats_purchase_document_type_missing");
        Assert.Contains(source.Issues, issue => issue.Code == "ats_purchase_support_missing");
        var foreignPreview = (await pacifico.GetFromJsonAsync<AtsPreviewResponse>(atsUrl, Ct))!;
        Assert.DoesNotContain(foreignPreview.Documents, row => row.DocumentId == confirmed.Id);
        var emptyPreview = (await andina.GetFromJsonAsync<AtsPreviewResponse>("/api/v1/reporting/ats/preview?year=2098&month=2", Ct))!;
        Assert.Equal(new DateOnly(2098, 2, 28), emptyPreview.Through);
        Assert.False(emptyPreview.CanExport);
        Assert.Empty(emptyPreview.Documents);
        Assert.Contains(emptyPreview.Issues, issue => issue.Code == "ats_period_empty");
        Assert.Contains(emptyPreview.Issues, issue => issue.Code == "ats_withholding_source_unavailable");

        var fiscal = new PurchaseFiscalDocumentRequest("01", "06", confirmed.PurchaseDate, "001", "002", "000000001", "1234567890",
            0m, 0m, 10m, 0m, 0m, 1.5m, 11.5m);
        var request = new RegisterPurchaseRequest(confirmed.SupplierId, confirmed.PurchaseDate, [new(product.Id, 1m, 10m)],
            FiscalDocument: fiscal);
        using var inconsistent = await andina.PostAsJsonAsync("/api/v1/purchases",
            request with { FiscalDocument = fiscal with { DocumentTotal = 11m } }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inconsistent.StatusCode);
        Assert.Equal("purchase_fiscal_total_mismatch",
            (await inconsistent.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());

        using var withoutMethod = await andina.PostAsJsonAsync("/api/v1/purchases",
            request with { FiscalDocument = fiscal with { TaxedBase = 600m, Vat = 90m, DocumentTotal = 690m } }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, withoutMethod.StatusCode);
        Assert.Equal("ats_purchase_payment_method_missing",
            (await withoutMethod.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());

        var withholding = new PurchaseIncomeWithholdingRequest(purchaseDate, "001", "002", "000000004", "1234567890",
            [new("312", 10m, 2m, 0.20m)]);
        using var incorrectWithholding = await andina.PostAsJsonAsync("/api/v1/purchases",
            request with { FiscalDocument = fiscal with { IncomeWithholding = withholding with { Lines = [new("312", 10m, 2m, 0.30m)] } } }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, incorrectWithholding.StatusCode);
        Assert.Equal("ats_income_withholding_total_mismatch",
            (await incorrectWithholding.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());

        var vatWithholding = new PurchaseVatWithholdingRequest(purchaseDate, "001", "002", "000000004", "1234567890",
            [new("1", 1.50m, 30m, 0.45m)]);
        using var excessiveVat = await andina.PostAsJsonAsync("/api/v1/purchases", request with
        {
            FiscalDocument = fiscal with { VatWithholding = vatWithholding with { Lines = [new("1", 2m, 30m, 0.60m)] } },
        }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, excessiveVat.StatusCode);
        Assert.Equal("ats_vat_withholding_exceeds_invoice_vat",
            (await excessiveVat.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());

        using var registered = await andina.PostAsJsonAsync("/api/v1/purchases", request with
        {
            FiscalDocument = fiscal with
            {
                PaymentMethodCodes = ["01", "20"],
                IncomeWithholding = withholding,
                VatWithholding = vatWithholding,
                AtsClassification = new(RelatedParty: false, ResidentPayment: true, WithholdingsComplete: true),
            },
        }, Ct);
        registered.EnsureSuccessStatusCode();
        var fiscalPurchase = (await registered.Content.ReadFromJsonAsync<PurchaseResponse>(Ct))!;
        await ConfirmAsync(andina, $"/api/v1/purchases/{fiscalPurchase.Id:D}/confirm");
        var saved = (await andina.GetFromJsonAsync<PurchaseResponse>($"/api/v1/purchases/{fiscalPurchase.Id:D}", Ct))!;
        Assert.Equal(11.5m, saved.FiscalDocument!.DocumentTotal);
        Assert.False(saved.FiscalDocument.RelatedParty);
        Assert.True(saved.FiscalDocument.ResidentPayment);
        Assert.True(saved.FiscalDocument.WithholdingsComplete);
        Assert.Equal(["01", "20"], saved.FiscalDocument.PaymentMethodCodes);
        Assert.Equal(0.20m, Assert.Single(saved.FiscalDocument.IncomeWithholding!.Lines).Amount);
        Assert.Equal(0.45m, Assert.Single(saved.FiscalDocument.VatWithholding!.Lines).Amount);
        Assert.Equal(10m, saved.TotalCost);
        var fiscalPreview = (await andina.GetFromJsonAsync<AtsPreviewResponse>(atsUrl, Ct))!;
        var fiscalSource = Assert.Single(fiscalPreview.Documents, row => row.DocumentId == fiscalPurchase.Id);
        Assert.Equal(1.5m, fiscalSource.Tax);
        Assert.Equal(0.20m, fiscalSource.IncomeTaxWithheld);
        Assert.Equal(0.45m, fiscalSource.VatWithheld);
        Assert.Contains(fiscalSource.Issues, issue => issue.Code == "ats_purchase_xml_unsupported");
        Assert.DoesNotContain(fiscalSource.Issues, issue => issue.Code == "ats_purchase_support_missing"
            || issue.Code == "ats_purchase_document_type_missing" || issue.Code == "ats_purchase_tax_breakdown_missing");
        using var foreignFiscal = await pacifico.GetAsync($"/api/v1/purchases/{fiscalPurchase.Id:D}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignFiscal.StatusCode);
    }

    [Fact]
    public async Task Completar_datos_fiscales_solo_permite_una_compra_confirmada_y_sin_comprobante()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var purchaseDate = new DateOnly(2067, 4, 12);
        await CreatePeriodAsync(andina, purchaseDate.Year, purchaseDate.Month);

        var inventoryCode = $"INV-{Guid.NewGuid():N}"[..24];
        var cashCode = $"CAJA-{Guid.NewGuid():N}"[..24];
        await CreateAccountAsync(andina, inventoryCode);
        await CreateAccountAsync(andina, cashCode);
        await using var accountMap = await ConfigurePostingAccountsAsync(andina,
            ("Inventory", inventoryCode), ("Cash", cashCode));

        var (purchase, _) = await CreateDraftAsync(andina, purchaseDate);
        var path = $"/api/v1/purchases/{purchase.Id:D}/fiscal-document";
        var request = new PurchaseFiscalDocumentRequest("01", "06", purchaseDate, "001", "001", "000000001", "1234567890",
            0m, 0m, 30m, 0m, 0m, 0m, 30m, ["01"],
            AtsClassification: new PurchaseAtsClassification(false, true, true));

        using var draftAttempt = await andina.PutAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, draftAttempt.StatusCode);
        Assert.Equal("purchase_fiscal_document_requires_confirmed_purchase",
            (await draftAttempt.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());

        await ConfirmAsync(andina, $"/api/v1/purchases/{purchase.Id:D}/confirm");
        using var foreignAttempt = await pacifico.PutAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignAttempt.StatusCode);

        using var response = await andina.PutAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = (await response.Content.ReadFromJsonAsync<PurchaseResponse>(Ct))!;
        Assert.Equal(request.DocumentTotal, saved.FiscalDocument!.DocumentTotal);
        Assert.Equal(request.PaymentMethodCodes, saved.FiscalDocument.PaymentMethodCodes);
        Assert.True(saved.FiscalDocument.ResidentPayment);

        using var duplicate = await andina.PutAsJsonAsync(path, request, Ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("purchase_fiscal_document_already_registered",
            (await duplicate.Content.ReadFromJsonAsync<JsonObject>(Ct))?["code"]?.GetValue<string>());
    }

    [Theory]
    [InlineData(true, "inventory_product_inactive")]
    [InlineData(false, "posting_account_not_configured")]
    public async Task Un_fallo_deja_el_borrador_sin_entrada_ni_asiento(bool failStock, string errorCode)
    {
        await using var api = new ErpApiFactory(db);
        var inventoryCode = $"INV-{Guid.NewGuid():N}"[..24];
        var cashCode = $"CAJA-{Guid.NewGuid():N}"[..24];
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await EnsureOpenYearAsync(andina, DateTime.UtcNow.Year);
        await CreateAccountAsync(andina, inventoryCode);
        await CreateAccountAsync(andina, cashCode);
        await using var inventoryMap = await ConfigurePostingAccountsAsync(andina, ("Inventory", inventoryCode));
        await using var initialCashMap = await ConfigurePostingAccountsAsync(andina,
            ("Cash", failStock ? cashCode : null));
        var (purchase, product) = await CreateDraftAsync(andina);
        if (failStock)
        {
            using var disabled = await andina.PatchAsJsonAsync($"/api/v1/products/{product.Id}/status", new { isActive = false }, Ct);
            disabled.EnsureSuccessStatusCode();
        }

        var path = $"/api/v1/purchases/{purchase.Id}";
        using var rejected = await andina.PostAsync($"{path}/confirm", null, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal(errorCode, problem!["code"].GetString());
        var draft = await andina.GetFromJsonAsync<PurchaseResponse>(path, Ct);
        Assert.Equal("Draft", draft!.Status);
        Assert.Null(draft.StockMovementId);
        Assert.Null(draft.JournalEntryId);
        await AssertReceiptAsync(purchase, product);

        if (!failStock)
        {
            await using var cashMap = await ConfigurePostingAccountsAsync(andina, ("Cash", cashCode));
            var confirmed = await ConfirmAsync(andina, $"{path}/confirm");
            await AssertReceiptAsync(purchase, product, confirmed, inventoryCode, cashCode);
        }
    }

    [Fact]
    public async Task Confirmar_compra_en_periodo_inexistente_o_cerrado_conserva_borrador_sin_entrada_ni_asiento()
    {
        await using var api = new ErpApiFactory(db);
        var inventoryCode = $"INV-{Guid.NewGuid():N}"[..24];
        var cashCode = $"CAJA-{Guid.NewGuid():N}"[..24];
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreateAccountAsync(andina, inventoryCode);
        await CreateAccountAsync(andina, cashCode);
        await using var accountMap = await ConfigurePostingAccountsAsync(andina,
            ("Inventory", inventoryCode), ("Cash", cashCode));

        var purchaseDate = new DateOnly(2031, 8, 12);
        var (purchase, product) = await CreateDraftAsync(andina, purchaseDate);
        var path = $"/api/v1/purchases/{purchase.Id}";

        using var missing = await andina.PostAsync($"{path}/confirm", null, Ct);
        await AssertRejectedPurchaseAsync(missing, "period_not_found", andina, path, purchase, product);

        var period = await CreatePeriodAsync(andina, 2031, 8);
        await ClosePeriodAsync(andina, period.Id);
        using var closed = await andina.PostAsync($"{path}/confirm", null, Ct);
        await AssertRejectedPurchaseAsync(closed, "period_closed", andina, path, purchase, product);

        await ReopenPeriodAsync(andina, period.Id, "habilitar recepción");
        var confirmed = await ConfirmAsync(andina, $"{path}/confirm");
        await AssertReceiptAsync(purchase, product, confirmed, inventoryCode, cashCode);

        await ClosePeriodAsync(andina, period.Id);
        var retried = await ConfirmAsync(andina, $"{path}/confirm");
        Assert.Equal(confirmed.StockMovementId, retried.StockMovementId);
        Assert.Equal(confirmed.JournalEntryId, retried.JournalEntryId);
    }

    [Fact]
    public async Task Compra_a_credito_se_liquida_en_dos_pagos_atomicos_y_aislados()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        var inventoryCode = $"INV-{Guid.NewGuid():N}"[..24];
        var payableCode = $"CXP-{Guid.NewGuid():N}"[..24];
        var cashCode = $"CAJA-{Guid.NewGuid():N}"[..24];
        await CreateAccountAsync(andina, inventoryCode);
        await CreateAccountAsync(andina, payableCode, "Liability", "Credit");
        await CreateAccountAsync(andina, cashCode);
        var bankCode = $"BANK-{Guid.NewGuid():N}"[..24];
        await CreateAccountAsync(andina, bankCode);
        const string bankUrl = "/api/v1/purchase-bank-accounts";
        using var configuredBank = await andina.PostAsJsonAsync(bankUrl,
            new CreatePurchaseBankAccountRequest("Banco de prueba", "0012", bankCode), Ct);
        configuredBank.EnsureSuccessStatusCode();
        var bank = (await configuredBank.Content.ReadFromJsonAsync<PurchaseBankAccountResponse>(Ct))!;
        Assert.Contains((await andina.GetFromJsonAsync<PurchaseBankAccountResponse[]>(bankUrl, Ct))!, item => item.Id == bank.Id);
        Assert.DoesNotContain((await pacifico.GetFromJsonAsync<PurchaseBankAccountResponse[]>(bankUrl, Ct))!, item => item.Id == bank.Id);
        var marchPeriod = await CreatePeriodAsync(andina, 2032, 3);
        await CreatePeriodAsync(andina, 2032, 4);
        await AssertBankStatementImportAsync(andina, pacifico, bank.Id);

        const string mapUrl = "/api/v1/accounting/posting-accounts";
        var original = (await andina.GetFromJsonAsync<PostingAccountResponse[]>(mapUrl, Ct))!;
        try
        {
            using var inventoryAssignment = await andina.PutAsJsonAsync($"{mapUrl}/Inventory", new { accountCode = inventoryCode }, Ct);
            inventoryAssignment.EnsureSuccessStatusCode();
            using var payableAssignment = await andina.PutAsJsonAsync($"{mapUrl}/AccountsPayable", new { accountCode = payableCode }, Ct);
            payableAssignment.EnsureSuccessStatusCode();
            using var cashAssignment = await andina.PutAsJsonAsync($"{mapUrl}/Cash", new { accountCode = cashCode }, Ct);
            cashAssignment.EnsureSuccessStatusCode();
            var purchaseDate = new DateOnly(2032, 3, 5);
            var dueDate = purchaseDate.AddDays(30);
            var (purchase, product) = await CreateDraftAsync(andina, purchaseDate, dueDate, unitCost: 10m);
            Assert.Equal(dueDate, purchase.DueDate);
            var confirmed = await ConfirmAsync(andina, $"/api/v1/purchases/{purchase.Id}/confirm");
            Assert.Equal("Confirmed", confirmed.Status);
            Assert.Equal(dueDate, confirmed.DueDate);
            await AssertReceiptAsync(purchase, product, confirmed, inventoryCode, payableCode);
            using var cancellation = await andina.PostAsJsonAsync($"/api/v1/purchases/{purchase.Id:D}/cancel",
                new CancelPurchaseRequest(Guid.NewGuid(), purchaseDate, "Corrección de prueba", "NC-CREDITO", true), Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, cancellation.StatusCode);
            var cancellationError = await cancellation.Content.ReadFromJsonAsync<JsonObject>(Ct);
            Assert.Equal("purchase_credit_correction_not_supported", cancellationError?["code"]?.GetValue<string>());

            var documentsUrl = $"/api/v1/purchase-payables/documents?supplierId={purchase.SupplierId:D}";
            var statementUrl = $"/api/v1/purchase-payables/suppliers/{purchase.SupplierId:D}/statement";
            const string balancesUrl = "/api/v1/purchase-payables/suppliers";
            var paymentUrl = $"/api/v1/purchase-payables/documents/{purchase.Id:D}/payments";
            var request = new RegisterPurchasePaymentRequest(Guid.NewGuid(), 40m, purchaseDate);
            Assert.Equal(100m, Assert.Single((await andina.GetFromJsonAsync<PagedResult<PayableDocumentResponse>>(documentsUrl, Ct))!.Items).Balance);
            Assert.Empty((await pacifico.GetFromJsonAsync<PagedResult<PayableDocumentResponse>>(documentsUrl, Ct))!.Items);
            Assert.DoesNotContain((await pacifico.GetFromJsonAsync<PagedResult<SupplierBalanceResponse>>(balancesUrl, Ct))!.Items,
                row => row.SupplierId == purchase.SupplierId);
            using var foreign = await pacifico.PostAsJsonAsync(paymentUrl, request, Ct);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            using var closedPeriod = await andina.PostAsJsonAsync(paymentUrl, request with { PaymentDate = purchaseDate.AddYears(1) }, Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, closedPeriod.StatusCode);
            Assert.Equal(100m, Assert.Single((await andina.GetFromJsonAsync<PagedResult<PayableDocumentResponse>>(documentsUrl, Ct))!.Items).Balance);

            var retries = await Task.WhenAll(PayAsync(andina, paymentUrl, request), PayAsync(andina, paymentUrl, request));
            var first = retries[0];
            Assert.Equal(first, retries[1]);
            Assert.Equal(60m, first.BalanceAfter);
            var current = await andina.GetFromJsonAsync<SupplierStatementResponse>($"{statementUrl}?asOf={dueDate:yyyy-MM-dd}", Ct);
            Assert.Equal(100m, current!.TotalCredit);
            Assert.Equal(40m, current.TotalPaid);
            Assert.Equal(60m, current.Aging.Current);
            Assert.Equal(60m, Assert.Single(current.Documents.Items).Balance);
            foreach (var (days, expected) in new (int Days, PayablesAging Expected)[]
            {
                (30, new(0m, 60m, 0m, 0m, 0m)),
                (31, new(0m, 0m, 60m, 0m, 0m)),
                (61, new(0m, 0m, 0m, 60m, 0m)),
                (91, new(0m, 0m, 0m, 0m, 60m)),
            })
            {
                var aged = await andina.GetFromJsonAsync<SupplierStatementResponse>($"{statementUrl}?asOf={dueDate.AddDays(days):yyyy-MM-dd}", Ct);
                Assert.Equal(expected, aged!.Aging);
            }
            using var foreignStatement = await pacifico.GetAsync(statementUrl, Ct);
            Assert.Equal(HttpStatusCode.NotFound, foreignStatement.StatusCode);
            var suppliers = await andina.GetFromJsonAsync<PagedResult<SupplierBalanceResponse>>(balancesUrl, Ct);
            var balance = Assert.Single(suppliers!.Items, row => row.SupplierId == purchase.SupplierId);
            Assert.Equal(60m, balance.Balance);
            Assert.Equal(1, balance.PendingDocuments);

            using var changed = await andina.PostAsJsonAsync(paymentUrl, request with { Amount = 50m }, Ct);
            Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
            using var overpayment = await andina.PostAsJsonAsync(paymentUrl,
                new RegisterPurchasePaymentRequest(Guid.NewGuid(), 61m, purchaseDate), Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, overpayment.StatusCode);
            var error = await overpayment.Content.ReadFromJsonAsync<JsonObject>(Ct);
            Assert.Equal("purchase_payment_exceeds_balance", error?["code"]?.GetValue<string>());

            var secondDate = purchaseDate.AddDays(1);
            var transfer = new RegisterPurchasePaymentRequest(Guid.NewGuid(), 60m, secondDate, "BankTransfer", bank.Id, " TR-001 ");
            using var foreignBankResponse = await pacifico.PostAsJsonAsync(bankUrl,
                new CreatePurchaseBankAccountRequest("Banco Pacífico de prueba", "0034", bankCode), Ct);
            foreignBankResponse.EnsureSuccessStatusCode();
            var foreignBank = (await foreignBankResponse.Content.ReadFromJsonAsync<PurchaseBankAccountResponse>(Ct))!;
            using var rejectedBank = await andina.PostAsJsonAsync(paymentUrl, transfer with { BankAccountId = foreignBank.Id }, Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejectedBank.StatusCode);
            var bankError = await rejectedBank.Content.ReadFromJsonAsync<JsonObject>(Ct);
            Assert.Equal("purchase_payment_bank_unavailable", bankError?["code"]?.GetValue<string>());
            var second = await PayAsync(andina, paymentUrl, transfer);
            Assert.Equal(0m, second.BalanceAfter);
            Assert.Equal("BankTransfer", second.Method);
            Assert.Equal(bank.Id, second.BankAccountId);
            Assert.Equal("TR-001", second.Reference);
            await AssertBankReconciliationAsync(andina, pacifico, bank.Id, first.Id, second.Id, marchPeriod.Id);
            using var disabledBank = await andina.PatchAsJsonAsync($"{bankUrl}/{bank.Id:D}/status",
                new SetPurchaseBankAccountStatusRequest(false), Ct);
            disabledBank.EnsureSuccessStatusCode();
            var reconciliationBanks = await andina.GetFromJsonAsync<PurchaseBankAccountResponse[]>($"{bankUrl}/reconciliation", Ct);
            Assert.Contains(reconciliationBanks!, account => account.Id == bank.Id && !account.IsActive);
            Assert.Equal(second, await PayAsync(andina, paymentUrl, transfer with { Reference = "TR-001" }));
            using var changedReference = await andina.PostAsJsonAsync(paymentUrl, transfer with { Reference = "TR-002" }, Ct);
            Assert.Equal(HttpStatusCode.Conflict, changedReference.StatusCode);
            Assert.Equal(first, await PayAsync(andina, paymentUrl, request));
            Assert.Empty((await andina.GetFromJsonAsync<PagedResult<PayableDocumentResponse>>(documentsUrl, Ct))!.Items);
            Assert.DoesNotContain((await andina.GetFromJsonAsync<PagedResult<SupplierBalanceResponse>>(balancesUrl, Ct))!.Items,
                row => row.SupplierId == purchase.SupplierId);
            var allSuppliers = await andina.GetFromJsonAsync<PagedResult<SupplierBalanceResponse>>($"{balancesUrl}?includeSettled=true", Ct);
            var settledSupplier = Assert.Single(allSuppliers!.Items, row => row.SupplierId == purchase.SupplierId);
            Assert.Equal(0m, settledSupplier.Balance);
            Assert.Equal(0, settledSupplier.PendingDocuments);
            var historical = await andina.GetFromJsonAsync<SupplierStatementResponse>($"{statementUrl}?asOf={purchaseDate:yyyy-MM-dd}", Ct);
            var settled = await andina.GetFromJsonAsync<SupplierStatementResponse>($"{statementUrl}?asOf={secondDate:yyyy-MM-dd}", Ct);
            Assert.Equal(60m, historical!.Outstanding);
            Assert.Equal(0m, settled!.Outstanding);
            Assert.Equal(100m, Assert.Single(settled.Documents.Items).Paid);
            await AssertPaymentJournalAsync(purchase.Id, payableCode, [(first, cashCode), (second, bankCode)]);
        }
        finally
        {
            foreach (var assignment in original.Where(row => row.Function is "Inventory" or "AccountsPayable" or "Cash"))
            {
                var path = $"{mapUrl}/{assignment.Function}";
                using var response = assignment.AccountCode is { } code
                    ? await andina.PutAsJsonAsync(path, new { accountCode = code }, CancellationToken.None)
                    : await andina.DeleteAsync(path, CancellationToken.None);
                response.EnsureSuccessStatusCode();
            }
        }
    }

    private static async Task<PurchasePaymentResponse> PayAsync(HttpClient client, string path, RegisterPurchasePaymentRequest request)
    {
        using var response = await client.PostAsJsonAsync(path, request, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<PurchasePaymentResponse>(Ct))!;
    }

    private async Task AssertPaymentJournalAsync(Guid purchaseId, string payable, (PurchasePaymentResponse Payment, string Account)[] payments)
    {
        await using var connection = new NpgsqlConnection(db.AppConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT set_config('app.tenant_id', @tenant, true);
            SELECT p.id, e.id, l.account_code, l.debit, l.credit
            FROM purchases.purchase_payments p
            JOIN accounting.journal_entries e ON e.id = p.journal_entry_id
            JOIN accounting.journal_entry_lines l ON l.journal_entry_id = e.id
            WHERE p.purchase_id = @purchase AND e.source_module = 'purchases' AND e.source_document_type = 'payment'
            ORDER BY p.amount, l.debit DESC;
            """, connection, transaction);
        command.Parameters.AddWithValue("tenant", DevelopmentSeeder.TenantAndinaId.ToString());
        command.Parameters.AddWithValue("purchase", purchaseId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.NextResultAsync(Ct));
        foreach (var (payment, account) in payments)
        {
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal((payment.Id, payment.JournalEntryId, payable.ToUpperInvariant(), payment.Amount, 0m),
                (reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetDecimal(3), reader.GetDecimal(4)));
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal((payment.Id, payment.JournalEntryId, account.ToUpperInvariant(), 0m, payment.Amount),
                (reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetDecimal(3), reader.GetDecimal(4)));
        }
        Assert.False(await reader.ReadAsync(Ct));
    }

    private static async Task EnsureOpenYearAsync(HttpClient client, int year)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounting/periods/generate-year", new { year }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<AccountingPeriodResponse> CreatePeriodAsync(HttpClient client, int year, int month)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounting/periods", new { year, month }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
    }

    private static async Task ClosePeriodAsync(HttpClient client, Guid periodId)
    {
        using var response = await client.PostAsJsonAsync($"/api/v1/accounting/periods/{periodId:D}/close", new { reason = "cierre de prueba" }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task ReopenPeriodAsync(HttpClient client, Guid periodId, string reason)
    {
        using var response = await client.PostAsJsonAsync($"/api/v1/accounting/periods/{periodId:D}/reopen", new { reason }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task AssertRejectedPurchaseAsync(
        HttpResponseMessage response, string expectedCode, HttpClient client, string path,
        PurchaseResponse purchase, ProductResponse product)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>(Ct);
        Assert.Equal(expectedCode, problem!["code"].GetString());
        var draft = await client.GetFromJsonAsync<PurchaseResponse>(path, Ct);
        Assert.Equal("Draft", draft!.Status);
        Assert.Null(draft.StockMovementId);
        Assert.Null(draft.JournalEntryId);
        await AssertReceiptAsync(purchase, product);
    }

    private static async Task CreateAccountAsync(HttpClient client, string code, string kind = "Asset", string balance = "Debit")
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest(code, code, kind, balance, null, true), Ct);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<PostingAccountMapScope> ConfigurePostingAccountsAsync(
        HttpClient client, params (string Function, string? Code)[] assignments)
    {
        const string mapUrl = "/api/v1/accounting/posting-accounts";
        var original = (await client.GetFromJsonAsync<PostingAccountResponse[]>(mapUrl, Ct))!;
        var changed = new List<PostingAccountResponse>();
        foreach (var (function, code) in assignments)
        {
            var previous = original.Single(row => row.Function == function);
            if (code is null && previous.AccountCode is null)
            {
                continue;
            }

            using var response = code is { } accountCode
                ? await client.PutAsJsonAsync($"{mapUrl}/{function}", new { accountCode }, Ct)
                : await client.DeleteAsync($"{mapUrl}/{function}", Ct);
            response.EnsureSuccessStatusCode();
            changed.Add(previous);
        }

        return new PostingAccountMapScope(client, changed);
    }

    private sealed class PostingAccountMapScope(
        HttpClient client, IReadOnlyList<PostingAccountResponse> original) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            const string mapUrl = "/api/v1/accounting/posting-accounts";
            foreach (var assignment in original)
            {
                using var response = assignment.AccountCode is { } code
                    ? await client.PutAsJsonAsync($"{mapUrl}/{assignment.Function}", new { accountCode = code }, CancellationToken.None)
                    : await client.DeleteAsync($"{mapUrl}/{assignment.Function}", CancellationToken.None);
                response.EnsureSuccessStatusCode();
            }
        }
    }

    [Fact]
    public async Task Anular_compra_revierte_stock_y_asiento_y_conserva_el_reintento_tras_el_cierre()
    {
        await using var api = new ErpApiFactory(db);
        var inventoryCode = $"INV-{Guid.NewGuid():N}"[..24];
        var cashCode = $"CAJA-{Guid.NewGuid():N}"[..24];
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreateAccountAsync(andina, inventoryCode);
        await CreateAccountAsync(andina, cashCode);
        await using var accountMap = await ConfigurePostingAccountsAsync(andina,
            ("Inventory", inventoryCode), ("Cash", cashCode));
        var date = new DateOnly(2093, 8, 10);
        using var opened = await andina.PostAsJsonAsync("/api/v1/accounting/periods", new { year = date.Year, month = date.Month }, Ct);
        Assert.Equal(HttpStatusCode.Created, opened.StatusCode);
        var period = (await opened.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
        var (purchase, product) = await CreateDraftAsync(andina, date);
        var path = $"/api/v1/purchases/{purchase.Id}";
        var confirmed = await ConfirmAsync(andina, $"{path}/confirm");
        var request = new CancelPurchaseRequest(Guid.CreateVersion7(), date, "Reintegro por entrega incorrecta", "NC-001", true);

        using var initialClose = await andina.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/close", new { reason = "Cierre inicial" }, Ct);
        Assert.Equal(HttpStatusCode.OK, initialClose.StatusCode);
        using var blocked = await andina.PostAsJsonAsync($"{path}/cancel", request, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        var kardexPath = $"/api/v1/products/{product.Id}/kardex?warehouseId={purchase.WarehouseId}";
        var before = (await andina.GetFromJsonAsync<KardexResponse>(kardexPath, Ct))!;
        Assert.Equal(10m, before.QuantityOnHand);
        Assert.Single(before.Entries.Items);

        using var reopened = await andina.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/reopen", new { reason = "Reapertura para corregir" }, Ct);
        Assert.Equal(HttpStatusCode.OK, reopened.StatusCode);
        using var response = await andina.PostAsJsonAsync($"{path}/cancel", request, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        var cancellation = (await response.Content.ReadFromJsonAsync<PurchaseCancellationResponse>(Ct))!;
        Assert.False(cancellation.AlreadyProcessed);
        Assert.Equal(30m, cancellation.TotalCost);

        var after = (await andina.GetFromJsonAsync<KardexResponse>(kardexPath, Ct))!;
        Assert.Equal(0m, after.QuantityOnHand);
        var returned = Assert.Single(after.Entries.Items, e => e.MovementId == cancellation.StockMovementId);
        Assert.Equal(confirmed.StockMovementId, returned.SourceDocumentId);
        var reversal = (await andina.GetFromJsonAsync<JournalEntryResponse>(
            $"/api/v1/journal-entries/{cancellation.JournalEntryId}", Ct))!;
        Assert.Equal(confirmed.JournalEntryId, reversal.SourceDocumentId);
        Assert.Equal(30m, reversal.Lines.Single(l => string.Equals(l.AccountCode, inventoryCode, StringComparison.OrdinalIgnoreCase)).Credit);
        Assert.Equal(30m, reversal.Lines.Single(l => string.Equals(l.AccountCode, cashCode, StringComparison.OrdinalIgnoreCase)).Debit);
        Assert.Contains("NC-001", reversal.Description, StringComparison.Ordinal);

        using var closed = await andina.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/close", new { reason = "Cierre de prueba" }, Ct);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        using var retry = await andina.PostAsJsonAsync($"{path}/cancel", request, Ct);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(cancellation with { AlreadyProcessed = true },
            await retry.Content.ReadFromJsonAsync<PurchaseCancellationResponse>(Ct));
    }

    [Fact]
    public async Task Devolver_parte_de_una_compra_contabiliza_solo_el_importe_y_limita_el_saldo()
    {
        await using var api = new ErpApiFactory(db);
        var inventoryCode = $"INV-{Guid.NewGuid():N}"[..24];
        var cashCode = $"CAJA-{Guid.NewGuid():N}"[..24];
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        await CreateAccountAsync(andina, inventoryCode);
        await CreateAccountAsync(andina, cashCode);
        await using var accountMap = await ConfigurePostingAccountsAsync(andina,
            ("Inventory", inventoryCode), ("Cash", cashCode));
        var date = new DateOnly(2091, 9, 10);
        using var period = await andina.PostAsJsonAsync("/api/v1/accounting/periods", new { year = date.Year, month = date.Month }, Ct);
        Assert.Equal(HttpStatusCode.Created, period.StatusCode);

        var (purchase, product) = await CreateDraftAsync(andina, date);
        var path = $"/api/v1/purchases/{purchase.Id}";
        var confirmed = await ConfirmAsync(andina, $"{path}/confirm");
        var line = Assert.Single(purchase.Lines);
        var request = new ReturnPurchaseRequest(Guid.CreateVersion7(), date, "Devolución parcial", "NC-PARCIAL-01", true,
            [new PurchaseReturnLineRequest(line.Id, 4m)]);

        using var returned = await andina.PostAsJsonAsync($"{path}/returns", request, Ct);
        Assert.True(returned.IsSuccessStatusCode, await returned.Content.ReadAsStringAsync(Ct));
        var correction = (await returned.Content.ReadFromJsonAsync<PurchaseCancellationResponse>(Ct))!;
        Assert.Equal(12m, correction.TotalCost);
        var entry = (await andina.GetFromJsonAsync<JournalEntryResponse>($"/api/v1/journal-entries/{correction.JournalEntryId}", Ct))!;
        Assert.Equal(confirmed.JournalEntryId, entry.SourceDocumentId);
        Assert.Equal("partial-reversal", entry.SourceDocumentType);
        Assert.Equal(12m, entry.TotalDebit);
        Assert.Equal(12m, entry.TotalCredit);
        Assert.Contains("NC-PARCIAL-01", entry.Description, StringComparison.Ordinal);

        using var retry = await andina.PostAsJsonAsync($"{path}/returns", request, Ct);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(correction with { AlreadyProcessed = true }, await retry.Content.ReadFromJsonAsync<PurchaseCancellationResponse>(Ct));

        using var exceeded = await andina.PostAsJsonAsync($"{path}/returns", request with
        {
            CorrectionId = Guid.CreateVersion7(),
            Lines = [new PurchaseReturnLineRequest(line.Id, 7m)],
        }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, exceeded.StatusCode);
        var kardex = (await andina.GetFromJsonAsync<KardexResponse>($"/api/v1/products/{product.Id}/kardex", Ct))!;
        Assert.Equal(6m, kardex.QuantityOnHand);
        var movement = Assert.Single(kardex.Entries.Items, e => e.MovementId == correction.StockMovementId);
        Assert.Equal(4m, movement.QuantityOut);
        Assert.Equal(confirmed.StockMovementId, movement.SourceDocumentId);
        var preview = (await andina.GetFromJsonAsync<AtsPreviewResponse>(
            "/api/v1/reporting/ats/preview?year=2091&month=9&periodReviewed=true", Ct))!;
        var source = Assert.Single(preview.Documents, row => row.DocumentId == correction.JournalEntryId);
        Assert.Equal("purchaseCorrection", source.Kind);
        Assert.Equal(purchase.Id, source.OriginDocumentId);
        Assert.Contains(source.Issues, issue => issue.Code == "ats_correction_fiscal_support_missing");
        Assert.False(preview.CanExport);
    }

    private static async Task<(PurchaseResponse Purchase, ProductResponse Product)> CreateDraftAsync(
        HttpClient client, DateOnly? purchaseDate = null, DateOnly? dueDate = null, decimal unitCost = 3m)
    {
        var products = await client.GetFromJsonAsync<PagedResult<ProductResponse>>("/api/v1/products?search=CUAD-001", Ct);
        var notebook = Assert.Single(products!.Items, product => product.Sku == "CUAD-001");
        using var productResponse = await client.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest($"CUAD-{Guid.NewGuid():N}"[..24], "Cuaderno para recepción", "Product", notebook.UnitId, 5m, "ZeroRated"), Ct);
        productResponse.EnsureSuccessStatusCode();
        var product = (await productResponse.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
        using var supplierResponse = await client.PostAsJsonAsync("/api/v1/suppliers",
            new SaveSupplierRequest("06", Guid.NewGuid().ToString("N")[..16], "Proveedor de cuadernos", null, null, null), Ct);
        supplierResponse.EnsureSuccessStatusCode();
        var supplier = (await supplierResponse.Content.ReadFromJsonAsync<SupplierResponse>(Ct))!;
        using var response = await client.PostAsJsonAsync("/api/v1/purchases",
            new RegisterPurchaseRequest(supplier.Id, purchaseDate, [new RegisterPurchaseLineRequest(product.Id, 10m, unitCost)], dueDate), Ct);
        response.EnsureSuccessStatusCode();
        return ((await response.Content.ReadFromJsonAsync<PurchaseResponse>(Ct))!, product);
    }

    private static async Task<PurchaseResponse> ConfirmAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsync(path, null, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<PurchaseResponse>(Ct))!;
    }

    private async Task AssertReceiptAsync(PurchaseResponse purchase, ProductResponse product,
        PurchaseResponse? confirmed = null, string? inventoryCode = null, string? cashCode = null)
    {
        await using var connection = new NpgsqlConnection(db.AppConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var tenant = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection, transaction);
        tenant.Parameters.AddWithValue("tenant", DevelopmentSeeder.TenantAndinaId.ToString());
        await tenant.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT quantity_on_hand, average_cost FROM inventory.stock_balances
            WHERE product_id = @product AND warehouse_id = @warehouse;
            SELECT id, total_cost FROM inventory.inventory_movements
            WHERE source_module = 'purchases' AND source_document_type = 'receipt' AND source_document_id = @purchase;
            SELECT e.id, l.account_code, l.debit, l.credit
            FROM accounting.journal_entries e JOIN accounting.journal_entry_lines l ON l.journal_entry_id = e.id
            WHERE e.source_module = 'purchases' AND e.source_document_type = 'receipt' AND e.source_document_id = @purchase
            ORDER BY l.debit DESC;
            """, connection, transaction);
        command.Parameters.AddWithValue("product", product.Id);
        command.Parameters.AddWithValue("warehouse", purchase.WarehouseId);
        command.Parameters.AddWithValue("purchase", purchase.Id);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        if (confirmed is null)
        {
            Assert.False(await reader.ReadAsync(Ct));
            Assert.True(await reader.NextResultAsync(Ct));
            Assert.False(await reader.ReadAsync(Ct));
            Assert.True(await reader.NextResultAsync(Ct));
            Assert.False(await reader.ReadAsync(Ct));
            return;
        }

        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(10m, reader.GetDecimal(0));
        Assert.Equal(Assert.Single(purchase.Lines).UnitCost, reader.GetDecimal(1));
        Assert.False(await reader.ReadAsync(Ct));
        Assert.True(await reader.NextResultAsync(Ct));
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal(confirmed.StockMovementId, reader.GetGuid(0));
        Assert.Equal(purchase.TotalCost, reader.GetDecimal(1));
        Assert.False(await reader.ReadAsync(Ct));
        Assert.True(await reader.NextResultAsync(Ct));
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal((confirmed.JournalEntryId, inventoryCode?.ToUpperInvariant(), purchase.TotalCost, 0m),
            ((Guid?)reader.GetGuid(0), reader.GetString(1), reader.GetDecimal(2), reader.GetDecimal(3)));
        Assert.True(await reader.ReadAsync(Ct));
        Assert.Equal((confirmed.JournalEntryId, cashCode?.ToUpperInvariant(), 0m, purchase.TotalCost),
            ((Guid?)reader.GetGuid(0), reader.GetString(1), reader.GetDecimal(2), reader.GetDecimal(3)));
        Assert.False(await reader.ReadAsync(Ct));
    }
}
