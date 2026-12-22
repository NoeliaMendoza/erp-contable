using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Modules.Sales.ViewModels;
using ERP.Frontend.Shared.Api;

namespace ERP.UnitTests.Frontend;

/// <summary>Pantallas pulidas para la entrega: Orvi flotante, facturas SRI, sucursales, auditoría y permisos legibles.</summary>
public sealed class PolishedScreensTests
{
    [Fact]
    public Task Orvi_flota_en_la_esquina_se_adapta_a_la_ventana_y_se_arrastra() => HeadlessUi.RunAsync(async () =>
    {
        var layer = new Canvas();
        var window = HeadlessUi.Show(layer, 1000, 700);
        HeadlessUi.Render(window);
        var orvi = new OrviChatPanel();
        orvi.FloatOver(layer);
        HeadlessUi.Render(window);

        // Esquina inferior derecha, con 16 px de margen y sin pasar el alto de la ventana.
        Assert.Equal(390, orvi.Width);
        Assert.Equal(668, orvi.Height);
        Assert.Equal(1000 - 390 - 16, Canvas.GetLeft(orvi));
        Assert.Equal(16, Canvas.GetTop(orvi));

        // Ventana más chica: se achica y sigue dentro.
        window.Width = 600;
        window.Height = 400;
        HeadlessUi.Render(window);
        await HeadlessUi.SettleAsync();
        Assert.Equal(368, orvi.Height);
        Assert.Equal(600 - 390 - 16, Canvas.GetLeft(orvi));

        // Se arrastra desde el encabezado y nunca sale de la ventana.
        var start = new Point(Canvas.GetLeft(orvi) + 150, Canvas.GetTop(orvi) + 20);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(-100, 0));
        window.MouseUp(start + new Point(-100, 0), MouseButton.Left);
        HeadlessUi.Render(window);
        Assert.Equal(600 - 390 - 16 - 100, Canvas.GetLeft(orvi));

        window.MouseDown(new Point(Canvas.GetLeft(orvi) + 150, Canvas.GetTop(orvi) + 20), MouseButton.Left);
        window.MouseMove(new Point(-5000, -5000));
        window.MouseUp(new Point(-5000, -5000), MouseButton.Left);
        Assert.Equal(0, Canvas.GetLeft(orvi));
        Assert.Equal(0, Canvas.GetTop(orvi));

        // Al cambiar el tamaño, la posición elegida por el usuario se respeta mientras quepa.
        window.Width = 640;
        HeadlessUi.Render(window);
        await HeadlessUi.SettleAsync();
        Assert.Equal(0, Canvas.GetLeft(orvi));

        orvi.Release();
        Assert.Empty(layer.Children);

        // Sin ventana principal se muestra dentro de la página, con tamaño fijo.
        var host = new Panel();
        orvi.ShowIn(host);
        Assert.Same(host, orvi.Parent);
        Assert.Equal(600, orvi.Height);
        orvi.Release();
        Assert.Empty(host.Children);
        window.Close();
    });

    [Fact]
    public async Task Facturas_SRI_cargan_solo_las_ventas_con_clave_de_acceso_y_paginan()
    {
        var requests = new List<string>();
        var key = string.Concat(Enumerable.Repeat("1234567", 7));
        var api = new SalesApi(new ErpApiClient(new HttpClient(new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            SaleResponse[] items =
            [
                Sale("V-000001", key, "SimulatedAuthorized"),
                Sale("V-000002", null, "NotRequested"),
            ];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new PagedResult<SaleResponse>(items, 40, 1, 15)),
                    Encoding.UTF8, "application/json"),
            };
        }))
        { BaseAddress = new Uri("https://api.test/") }));

        var vm = new SriIssuancePendingViewModel(api);
        await HeadlessUiWait(() => vm.Loaded && !vm.IsBusy);

        var row = Assert.Single(vm.Invoices);
        Assert.Equal("001-001-000000001", row.InvoiceNumber);
        Assert.Equal(3, vm.TotalPages);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.CanGoPrevious);
        Assert.True(vm.CanGoNext);

        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Page);
        await vm.PreviousCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Page);
        await vm.PreviousCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.Page);
        Assert.Contains(requests, r => r.Contains("page=2", StringComparison.Ordinal));

        Assert.Equal("Anulada", new ElectronicInvoiceRow(Sale("V-9", key, "SimulatedAuthorized") with { Status = "Cancelled" }).StatusLabel);
        Assert.Equal("Firmada (pruebas)", new ElectronicInvoiceRow(Sale("V-9", key, "SimulatedSigned")).StatusLabel);
        Assert.Equal("Generada", new ElectronicInvoiceRow(Sale("V-9", key, "SimulatedGenerated")).StatusLabel);
        Assert.Equal("V-9", new ElectronicInvoiceRow(Sale("V-9", key, "SimulatedGenerated") with { InvoiceSequential = null }).InvoiceNumber);
        Assert.Equal("123", new ElectronicInvoiceRow(Sale("V-9", "123", "Otro")).AccessKeyLabel);
    }

    [Fact]
    public void Sucursal_muestra_estado_accion_y_ciudad_en_espanol()
    {
        var active = new Branch(Guid.NewGuid(), "MATRIZ", "Matriz", null, " Santo Domingo ", true);
        Assert.Equal("Activa", active.StatusLabel);
        Assert.Equal("Desactivar", active.StatusActionLabel);
        Assert.Equal("Santo Domingo", active.LocationLabel);

        var inactive = active with { IsActive = false, City = null };
        Assert.Equal("Inactiva", inactive.StatusLabel);
        Assert.Equal("Activar", inactive.StatusActionLabel);
        Assert.Equal("Sin ciudad registrada", inactive.LocationLabel);
    }

    [Fact]
    public void Auditoria_traduce_acciones_y_muestra_hora_local()
    {
        var at = new DateTimeOffset(2026, 12, 21, 15, 30, 0, TimeSpan.Zero);
        var entry = new AuditEntry(Guid.NewGuid(), Guid.NewGuid(), null, null, at, "branch.suspended", null);

        Assert.Equal("Desactivó una sucursal", entry.ActionLabel);
        Assert.Equal("Sistema", entry.ActorLabel);
        Assert.Equal(at.ToLocalTime().ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture), entry.WhenLabel);
        Assert.Equal("otra.accion", (entry with { Action = "otra.accion" }).ActionLabel);
        Assert.Equal("ana@demo.local", (entry with { ActorEmail = "ana@demo.local" }).ActorLabel);

        Assert.Null(AuditEntry.KnownActions[0].Code);
        Assert.Equal("Todas las acciones", AuditEntry.KnownActions[0].ToString());
    }

    [Fact]
    public void Permisos_se_agrupan_por_modulo_en_espanol()
    {
        Assert.Equal("Inventario", PermissionModules.NameOf("inventory.products.read"));
        Assert.Equal("Asistente Orvi", PermissionModules.NameOf("assistant.use"));
        Assert.Equal("Bodega", PermissionModules.NameOf("bodega.algo"));
        Assert.Equal("Otros", PermissionModules.NameOf(""));
        Assert.True(PermissionModules.OrderOf("Inventario") < PermissionModules.OrderOf("Configuración"));
        Assert.Equal(9, PermissionModules.OrderOf("Bodega"));

        var role = new PlatformRole(Guid.NewGuid(), "Caja", false, ["sales.customers.read", "inventory.products.read", "sales.invoices.issue"]);
        Assert.Equal("3 permisos en Inventario y Ventas", role.PermissionsSummary);
    }

    private static SaleResponse Sale(string number, string? key, string electronicStatus) =>
        new(Guid.NewGuid(), number, "Cliente", null, new DateOnly(2026, 12, 1), "Confirmed", 10m, 1.5m, 11.5m,
            electronicStatus, null, null, key is null ? null : 1, key, "001", "001", []);

    private static async Task HeadlessUiWait(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
