using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

/// <summary>Bodegas: listado, búsqueda, alta, cambio de nombre, estados y errores de la API.</summary>
public sealed class WarehousesFrontendTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private sealed class Backend
    {
        public List<WarehouseItem> Rows { get; } =
        [
            new(Guid.NewGuid(), "SUR", "Bodega sur", false, true),
            new(Guid.NewGuid(), "PRINCIPAL", "Bodega principal", true, true),
            new(Guid.NewGuid(), "VIEJA", "Bodega vieja", false, false),
        ];

        public List<(HttpMethod Method, string Url, string? Body)> Requests { get; } = [];
        public bool RejectCode { get; set; }

        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var url = request.RequestUri!.PathAndQuery;
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            Requests.Add((request.Method, url, body));
            if (request.Method == HttpMethod.Get)
            {
                return Ok(Rows);
            }

            if (request.Method == HttpMethod.Post)
            {
                if (RejectCode)
                {
                    return OperationsDashboardFrontendTests.Json(HttpStatusCode.BadRequest,
                        """{ "title": "Datos no válidos", "status": 400, "errors": { "code": ["El código solo admite letras, números, guion y guion bajo."] } }""");
                }

                var created = JsonSerializer.Deserialize<CreateWarehouse>(body!, Web)!;
                var row = new WarehouseItem(Guid.NewGuid(), created.Code.ToUpperInvariant(), created.Name, false, true);
                Rows.Add(row);
                return Ok(row);
            }

            var id = Guid.Parse(url.Split('/')[4]);
            var index = Rows.FindIndex(w => w.Id == id);
            if (request.Method == HttpMethod.Put)
            {
                Rows[index] = Rows[index] with { Name = JsonSerializer.Deserialize<RenameWarehouse>(body!, Web)!.Name };
            }
            else
            {
                Rows[index] = Rows[index] with { IsActive = JsonSerializer.Deserialize<ChangeStatus>(body!, Web)!.IsActive };
            }

            return Ok(Rows[index]);
        }

        private static HttpResponseMessage Ok(object value) =>
            OperationsDashboardFrontendTests.Json(HttpStatusCode.OK, JsonSerializer.Serialize(value, Web));
    }

    private static (WarehousesViewModel Model, Backend Backend) Create(bool canManage = true)
    {
        var backend = new Backend();
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(OperationsDashboardFrontendTests.TenantId, "Comercial Andina Demo S.A.");
        session.SetTenantDetails(canManage ? ["inventory.kardex.read", "inventory.warehouses.manage"] : ["inventory.kardex.read"], ["inventory"]);
        var api = new ErpApiClient(new HttpClient(new OperationsDashboardFrontendTests.StubHandler(backend.Respond))
        {
            BaseAddress = new Uri("https://api.test/"),
        });
        return (new WarehousesViewModel(new InventoryApi(api), session), backend);
    }

    [Fact]
    public async Task Lista_activas_con_la_principal_primero_y_filtra_por_texto()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (vm, _) = Create();
            var window = HeadlessUi.Show(new WarehousesView { DataContext = vm });
            await HeadlessUi.WaitUntilAsync(() => vm.Warehouses.Count == 2 && !vm.IsBusy);
            HeadlessUi.Render(window);

            Assert.Equal(["PRINCIPAL", "SUR"], vm.Warehouses.Select(w => w.Code));
            Assert.Equal("2 bodega(s), 2 activa(s)", vm.CountLabel);
            var toggles = window.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Content is "Desactivar" or "Activar" && b.IsEffectivelyVisible).ToList();
            Assert.Single(toggles);

            vm.IncludeInactive = true;
            Assert.Equal(["PRINCIPAL", "SUR", "VIEJA"], vm.Warehouses.Select(w => w.Code));
            vm.Search = "vie";
            Assert.Equal("VIEJA", Assert.Single(vm.Warehouses).Code);
            vm.Search = "nada";
            Assert.True(vm.IsEmpty);
            window.Close();
        });
    }

    [Fact]
    public async Task Crea_y_renombra_sin_permitir_cambiar_el_codigo()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);

        vm.Code = "norte";
        vm.Name = "Bodega norte";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Bodega NORTE guardada.", vm.SuccessMessage);
        Assert.Contains(vm.Warehouses, w => w.Code == "NORTE");
        Assert.Equal("Nueva bodega", vm.FormTitle);

        vm.EditCommand.Execute(vm.Warehouses.Single(w => w.Code == "SUR"));
        Assert.False(vm.CanEditCode);
        Assert.Equal("Editar SUR", vm.FormTitle);
        vm.Name = "Bodega sur renovada";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains(backend.Requests, r => r.Method == HttpMethod.Put && r.Body!.Contains("Bodega sur renovada", StringComparison.Ordinal));
        Assert.Equal("Bodega sur renovada", vm.Warehouses.Single(w => w.Code == "SUR").Name);
    }

    [Fact]
    public async Task Valida_campos_vacios_sin_llamar_a_la_api_y_muestra_errores_del_servidor()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);
        var before = backend.Requests.Count;

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Ingrese el código de la bodega.", vm.CodeError);
        Assert.Equal("Ingrese el nombre de la bodega.", vm.NameError);
        Assert.Equal(before, backend.Requests.Count);

        backend.RejectCode = true;
        vm.Code = "con espacio";
        vm.Name = "Bodega";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("El código solo admite letras, números, guion y guion bajo.", vm.CodeError);
        Assert.NotNull(vm.ErrorMessage);
    }

    [Fact]
    public async Task Desactiva_con_confirmacion_y_no_ofrece_desactivar_la_principal()
    {
        var (vm, backend) = Create();
        await vm.LoadCommand.ExecuteAsync(null);

        vm.AskToggleCommand.Execute(vm.Warehouses.Single(w => w.IsDefault));
        Assert.Null(vm.PendingToggle);

        vm.AskToggleCommand.Execute(vm.Warehouses.Single(w => w.Code == "SUR"));
        Assert.NotNull(vm.PendingToggle);
        await vm.ConfirmToggleCommand.ExecuteAsync(null);

        Assert.Equal("Bodega SUR desactivada.", vm.SuccessMessage);
        Assert.DoesNotContain(vm.Warehouses, w => w.Code == "SUR");
        Assert.Contains(backend.Requests, r => r.Method == HttpMethod.Patch && r.Url.EndsWith("/status", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sin_permiso_de_bodegas_solo_consulta()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var (vm, _) = Create(canManage: false);
            var window = HeadlessUi.Show(new WarehousesView { DataContext = vm });
            await HeadlessUi.WaitUntilAsync(() => vm.Warehouses.Count == 2 && !vm.IsBusy);
            HeadlessUi.Render(window);

            Assert.False(vm.CanWrite);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                b => b.IsEffectivelyVisible && b.Content is "Desactivar" or "Activar");
            window.Close();
        });
    }
}
