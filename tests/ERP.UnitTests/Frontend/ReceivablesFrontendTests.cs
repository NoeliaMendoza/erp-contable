using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Modules.Sales.Views;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>Cartera: facturas vencidas, estado de cuenta con antigüedad y registro de cobros.</summary>
public sealed class ReceivablesFrontendTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid OtherCustomerId = Guid.NewGuid();
    private static readonly Guid SaleId = Guid.NewGuid();
    private static readonly Guid BankId = Guid.NewGuid();

    private sealed class Backend
    {
        public decimal Balance { get; set; } = 120m;
        public bool BanksForbidden { get; set; }
        public List<(HttpMethod Method, string Url, string? Body)> Requests { get; } = [];

        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var url = request.RequestUri!.PathAndQuery;
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            Requests.Add((request.Method, url, body));
            if (url.StartsWith("/api/v1/customers", StringComparison.Ordinal))
            {
                return Ok(new PagedResult<CustomerItem>(
                [
                    new(OtherCustomerId, "Cedula", "0102030405", "Zeta Comercial", null, null, null, true, null),
                    new(CustomerId, "Ruc", "0990000000001", "Andes Distribuciones", null, null, null, true, null),
                ], 2, 1, 100));
            }

            if (url.StartsWith("/api/v1/sales/overdue", StringComparison.Ordinal))
            {
                SaleResponse[] overdue = Balance > 0m
                    ? [new(SaleId, "001-001-000000045", "Andes Distribuciones", CustomerId, new DateOnly(2026, 10, 1), "Confirmed",
                        200m, 30m, 230m, "NotRequested", null, null, 45, null, "001", "001", [], true, new DateOnly(2026, 11, 1))]
                    : [];
                return Ok(new PagedResult<SaleResponse>(overdue, overdue.Length, 1, 15));
            }

            if (url.StartsWith("/api/v1/purchase-bank-accounts", StringComparison.Ordinal))
            {
                return BanksForbidden
                    ? OperationsDashboardFrontendTests.Json(HttpStatusCode.Forbidden, """{ "title": "Sin permiso", "status": 403 }""")
                    : Ok(new[] { new CollectionBankAccount(BankId, "Banco Pichincha", "4321", true) });
            }

            if (url.Contains("/statement", StringComparison.Ordinal))
            {
                ReceivableItem[] items = Balance > 0m
                    ? [new(SaleId, "001-001-000000045", new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1), Balance, 42, "Vencida")]
                    : [];
                return Ok(new CustomerStatement(CustomerId, "Andes Distribuciones", Balance, Balance,
                    new ReceivablesAging(0m, 0m, Balance, 0m, 0m), items));
            }

            if (url.EndsWith("/collections", StringComparison.Ordinal))
            {
                var collection = JsonSerializer.Deserialize<RegisterSaleCollection>(body!, Web)!;
                Balance -= collection.Amount;
                return Ok(new SaleCollectionResult(Guid.NewGuid(), SaleId, collection.Date, collection.Amount, Balance,
                    collection.BankAccountId, collection.Reference, Guid.NewGuid()));
            }

            return OperationsDashboardFrontendTests.Json(HttpStatusCode.NotFound, """{ "title": "No encontrado", "status": 404 }""");
        }

        private static HttpResponseMessage Ok(object value) =>
            OperationsDashboardFrontendTests.Json(HttpStatusCode.OK, JsonSerializer.Serialize(value, Web));
    }

    private static (ReceivablesViewModel Model, Backend Backend) Create(bool canCollect = true, Backend? backend = null)
    {
        backend ??= new Backend();
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(OperationsDashboardFrontendTests.TenantId, "Comercial Andina Demo S.A.");
        string[] permissions = canCollect
            ? ["sales.receivables.read", "sales.invoices.read", "sales.customers.read", "sales.receivables.collect"]
            : ["sales.receivables.read", "sales.invoices.read", "sales.customers.read"];
        session.SetTenantDetails(permissions, ["sales"]);
        var api = new ErpApiClient(new HttpClient(new OperationsDashboardFrontendTests.StubHandler(backend.Respond))
        {
            BaseAddress = new Uri("https://api.test/"),
        });
        return (new ReceivablesViewModel(new SalesApi(api), session), backend);
    }

    [Fact]
    public async Task Lista_vencidas_y_abre_el_estado_de_cuenta_del_cliente_con_su_antiguedad()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (vm, _) = Create();
            var window = HeadlessUi.Show(new ReceivablesView { DataContext = vm }, 1366, 768);
            await HeadlessUi.WaitUntilAsync(() => vm.Overdue.Count == 1 && !vm.IsBusy);

            Assert.Equal("1 factura(s) vencida(s)", vm.OverdueLabel);
            Assert.Equal(["Andes Distribuciones", "Zeta Comercial"], vm.Customers.Select(c => c.Name));
            Assert.False(vm.HasStatement);

            vm.ShowCustomerCommand.Execute(vm.Overdue[0]);
            await HeadlessUi.WaitUntilAsync(() => vm.HasStatement && !vm.IsBusy);
            HeadlessUi.Render(window);

            Assert.Equal("Estado de cuenta de Andes Distribuciones", vm.StatementTitle);
            Assert.Equal("Saldo pendiente USD 120,00", vm.OutstandingLabel);
            Assert.Equal(["Por vencer", "1 a 30 días", "31 a 60 días", "61 a 90 días", "Más de 90 días"], vm.Aging.Select(a => a.Label));
            Assert.Equal(120m, vm.Aging.Single(a => a.HasAmount).Amount);
            var item = Assert.Single(vm.ItemsPage.Items);
            Assert.Equal("42 día(s)", item.DaysLabel);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Cobrar" && t.IsEffectivelyVisible);
            window.Close();
        });
    }

    [Fact]
    public async Task Registra_un_cobro_parcial_y_recarga_el_saldo()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedCustomer = vm.Customers.Single(c => c.Id == CustomerId);
        await vm.LoadStatementCommand.ExecuteAsync(null);

        vm.StartCollectionCommand.Execute(vm.Items[0]);
        Assert.Equal("Cobrar 001-001-000000045", vm.CollectTitle);
        Assert.Equal("120,00", vm.AmountText);
        Assert.Equal(BankId, vm.SelectedBank?.Id);

        vm.AmountText = "50";
        vm.Reference = "  DEP-889  ";
        vm.CollectionDate = new DateTime(2026, 12, 10);
        await vm.CollectCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.Equal("Cobro de USD 50,00 registrado en 001-001-000000045. Saldo pendiente USD 70,00.", vm.SuccessMessage);
        Assert.False(vm.IsCollecting);
        Assert.Equal(70m, vm.Items[0].Amount);
        var sent = backend.Requests.Single(r => r.Url.EndsWith("/collections", StringComparison.Ordinal));
        Assert.Contains("\"reference\":\"DEP-889\"", sent.Body, StringComparison.Ordinal);
        Assert.Contains("\"date\":\"2026-12-10\"", sent.Body, StringComparison.Ordinal);
        Assert.Contains($"/api/v1/sales/{SaleId:D}/collections", sent.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Valida_monto_y_referencia_sin_llamar_a_la_api()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedCustomer = vm.Customers.Single(c => c.Id == CustomerId);
        await vm.LoadStatementCommand.ExecuteAsync(null);
        vm.StartCollectionCommand.Execute(vm.Items[0]);

        vm.AmountText = "500";
        await vm.CollectCommand.ExecuteAsync(null);
        Assert.Equal("El cobro no puede superar el saldo de USD 120,00.", vm.AmountError);
        Assert.Equal("Ingrese la referencia del depósito o transferencia.", vm.ReferenceError);

        vm.AmountText = "10,555";
        vm.Reference = "DEP-1";
        await vm.CollectCommand.ExecuteAsync(null);
        Assert.Equal("Ingrese un valor mayor a cero, con hasta dos decimales, por ejemplo 74,35.", vm.AmountError);
        Assert.Null(vm.ReferenceError);
        Assert.DoesNotContain(backend.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task Acepta_coma_decimal_y_borra_el_error_al_corregir_el_monto()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedCustomer = vm.Customers.Single(c => c.Id == CustomerId);
        await vm.LoadStatementCommand.ExecuteAsync(null);
        vm.StartCollectionCommand.Execute(vm.Items[0]);

        vm.AmountText = "abc";
        vm.Reference = "DEP-104518";
        await vm.CollectCommand.ExecuteAsync(null);
        Assert.NotNull(vm.AmountError);

        vm.AmountText = "50,25";
        Assert.Null(vm.AmountError);
        vm.CollectionDate = new DateTime(2026, 12, 10);
        await vm.CollectCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        var sent = backend.Requests.Single(r => r.Url.EndsWith("/collections", StringComparison.Ordinal));
        Assert.Contains("\"amount\":50.25", sent.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("74,35", true, 74.35)]
    [InlineData("74.35", true, 74.35)]
    [InlineData(" 10 ", true, 10)]
    [InlineData("1.234,50", false, 0)]
    [InlineData("", false, 0)]
    [InlineData("-5", false, 0)]
    public void Lee_montos_con_coma_o_punto_sin_separador_de_miles(string text, bool valid, double expected)
    {
        Assert.Equal(valid, ReceivablesViewModel.TryParseAmount(text, out var amount));
        Assert.Equal((decimal)expected, amount);
    }

    [Fact]
    public async Task Cobro_total_cierra_el_formulario_y_deja_la_cartera_al_dia()
    {
        var (vm, _) = Create();
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedCustomer = vm.Customers.Single(c => c.Id == CustomerId);
        await vm.LoadStatementCommand.ExecuteAsync(null);
        vm.StartCollectionCommand.Execute(vm.Items[0]);
        vm.Reference = "TRF-2";
        await vm.CollectCommand.ExecuteAsync(null);

        Assert.False(vm.IsCollecting);
        Assert.True(vm.ShowStatementEmpty);
        Assert.True(vm.ShowOverdueEmpty);
    }

    [Fact]
    public async Task Sin_permiso_de_cobro_solo_consulta_y_no_pide_bancos()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (vm, backend) = Create(canCollect: false);
            var window = HeadlessUi.Show(new ReceivablesView { DataContext = vm }, 1366, 768);
            await HeadlessUi.WaitUntilAsync(() => vm.Overdue.Count == 1 && !vm.IsBusy);
            vm.SelectedCustomer = vm.Customers.Single(c => c.Id == CustomerId);
            await HeadlessUi.WaitUntilAsync(() => vm.HasStatement && !vm.IsBusy);
            HeadlessUi.Render(window);

            Assert.False(vm.CanCollect);
            Assert.DoesNotContain(backend.Requests, r => r.Url.Contains("bank-accounts", StringComparison.Ordinal));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Cobrar" && t.IsEffectivelyVisible);
            window.Close();
        });
    }

    [Fact]
    public async Task Sin_acceso_a_bancos_lo_explica_en_el_campo_de_cuenta()
    {
        var (vm, _) = Create(backend: new Backend { BanksForbidden = true });
        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.HasBanks);
        Assert.StartsWith("No tiene acceso a las cuentas bancarias", vm.BankError, StringComparison.Ordinal);
    }
}
