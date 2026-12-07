using System.Net;
using System.Text;
using System.Text.Json;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;

namespace ERP.UnitTests.Frontend;

public sealed class FixedAssetsFrontendTests
{
    private const string Route = "/api/v1/accounting/fixed-assets";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pantalla_carga_crea_activo_terreno_y_consulta_reconciliacion()
    {
        var asset = Asset();
        var routes = new List<string>();
        var vm = CreateViewModel(req =>
        {
            routes.Add(req.Method + " " + req.RequestUri!.PathAndQuery);
            if (req.Method == HttpMethod.Post)
                return Json(HttpStatusCode.OK, asset);
            return Json(HttpStatusCode.OK, new[] { asset });
        });
        await vm.LoadCommand.ExecutionTask!;

        Assert.True(vm.CanWrite);
        Assert.True(vm.CanPost);
        Assert.True(vm.CanReconcile);
        Assert.True(vm.CanReverse);
        Assert.Single(vm.Assets);
        Assert.Contains(routes, route => route.StartsWith("GET " + Route + "/depreciation/preview?year=", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.StartsWith("GET " + Route + "/depreciation?year=", StringComparison.Ordinal));

        vm.Code = "TER-01";
        vm.Description = "Terreno norte";
        vm.IsLand = true;
        vm.AcquisitionDate = new DateTime(2026, 1, 2);
        vm.AcquisitionCost = "1000";
        vm.ResidualValue = "100";
        vm.UsefulLifeMonths = 120;
        vm.AssetAccountCode = "1501";
        vm.AccumulatedDepreciationAccountCode = "1591";
        vm.DepreciationExpenseAccountCode = "5101";
        vm.DisposalGainAccountCode = "7101";
        vm.DisposalLossAccountCode = "6101";
        vm.CostCenterId = "no-es-guid";

        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.Code);
        Assert.Equal(string.Empty, vm.Description);
        Assert.Equal(string.Empty, vm.AcquisitionCost);
        Assert.Contains("POST " + Route, routes);
    }

    [Fact]
    public async Task Formulario_invalido_no_envia_y_creacion_con_centro_de_costo_valido()
    {
        var posts = new List<string>();
        var asset = Asset();
        var vm = CreateViewModel(req =>
        {
            if (req.Method == HttpMethod.Post)
            {
                posts.Add(req.Content!.ReadAsStringAsync(Ct).GetAwaiter().GetResult());
                return Json(HttpStatusCode.OK, asset);
            }
            return Json(HttpStatusCode.OK, Array.Empty<FixedAssetItem>());
        });
        await vm.LoadCommand.ExecutionTask!;

        vm.AcquisitionDate = null;
        vm.AcquisitionCost = "no-numero";
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Empty(posts);
        Assert.Equal("Revise la fecha, el costo y el valor residual del activo.", vm.ErrorMessage);

        vm.AcquisitionDate = new DateTime(2025, 5, 10);
        vm.Code = "TER-01";
        vm.Description = "Terreno";
        vm.IsLand = true;
        vm.AcquisitionCost = "1200.50";
        vm.ResidualValue = "200.25";
        vm.CostCenterId = Guid.NewGuid().ToString();
        await vm.CreateCommand.ExecuteAsync(null);
        using var json = JsonDocument.Parse(Assert.Single(posts));
        Assert.Equal("TER-01", json.RootElement.GetProperty("code").GetString());
        Assert.Equal(0, json.RootElement.GetProperty("usefulLifeMonths").GetInt32());
        Assert.Equal(1200.50m, json.RootElement.GetProperty("acquisitionCost").GetDecimal());
        Assert.Equal(vm.CostCenterId, json.RootElement.GetProperty("costCenterId").GetString());
    }

    [Fact]
    public async Task Depreciacion_baja_y_reconciliacion_actualizan_sus_listas()
    {
        var asset = Asset();
        var preview = new AssetDepreciationPreviewItem(asset.Id, asset.Code, asset.Description,
            new DateOnly(2026, 2, 1), 0m, 900m, 75m);
        var posted = new AssetDepreciationItem(Guid.NewGuid(), asset.Id, asset.Code, asset.Description,
            preview.Period, preview.Amount, Guid.NewGuid(), DateTimeOffset.UtcNow, false, null);
        var disposal = new FixedAssetDisposalItem(Guid.NewGuid(), asset.Id, asset.Code, new DateOnly(2026, 3, 1),
            "Venta", 800m, 100m, Guid.NewGuid(), DateTimeOffset.UtcNow, false, null);
        var routes = new List<string>();
        var vm = CreateViewModel(req =>
        {
            routes.Add(req.Method + " " + req.RequestUri!.PathAndQuery);
            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath.EndsWith("/disposals", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, disposal);
            if (req.Method == HttpMethod.Post)
                return Json(HttpStatusCode.OK, posted);
            if (req.RequestUri.AbsolutePath.EndsWith("/depreciation/preview", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, new[] { preview });
            if (req.RequestUri.AbsolutePath.EndsWith("/depreciation", StringComparison.Ordinal)
                && req.Method == HttpMethod.Get)
                return Json(HttpStatusCode.OK, new[] { posted });
            if (req.RequestUri.AbsolutePath.EndsWith("/reconciliation", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, new[] { new FixedAssetReconciliationItem("1501", "Activos", 1000m, 1000m, 0m) });
            return Json(HttpStatusCode.OK, new[] { asset });
        });
        await vm.LoadCommand.ExecutionTask!;

        await vm.PreviewCommand.ExecuteAsync(null);
        await vm.PostCommand.ExecuteAsync(preview);
        await vm.PostCommand.ExecuteAsync(preview);
        vm.SelectAssetCommand.Execute(null);
        vm.SelectedAsset = asset;
        vm.DisposalDate = new DateTime(2026, 3, 1);
        vm.DisposalReason = "  Venta  ";
        vm.Proceeds = "800.00";
        await vm.DisposeCommand.ExecuteAsync(null);
        await vm.ReconcileCommand.ExecuteAsync(null);

        Assert.Single(vm.PreviewRows);
        Assert.Single(vm.PostedRows);
        Assert.Single(vm.Reconciliation);
        Assert.Contains(routes, route => route.StartsWith("POST " + Route + $"/{asset.Id}/depreciation/", StringComparison.Ordinal));
        Assert.Contains(routes, route => route.StartsWith("POST " + Route + $"/{asset.Id}/disposals", StringComparison.Ordinal));
        Assert.Contains("GET " + Route + "/reconciliation", routes);
        Assert.Equal(string.Empty, vm.DisposalReason);
    }

    [Fact]
    public async Task Acciones_con_datos_incompletos_o_sin_permisos_no_hacen_cambios()
    {
        var requests = 0;
        var vm = CreateViewModel(_ =>
        {
            requests++;
            return Json(HttpStatusCode.OK, Array.Empty<FixedAssetItem>());
        }, canManage: false);
        await vm.LoadCommand.ExecutionTask!;
        requests = 0;

        Assert.False(vm.CanWrite);
        Assert.False(vm.CanPost);
        Assert.False(vm.CanReconcile);
        Assert.False(vm.CanReverse);
        await vm.PostCommand.ExecuteAsync(null);
        await vm.DisposeCommand.ExecuteAsync(null);
        vm.SelectedAsset = Asset();
        vm.DisposalDate = new DateTime(2026, 2, 1);
        vm.Proceeds = "invalido";
        await vm.DisposeCommand.ExecuteAsync(null);
        Assert.Equal(0, requests);
    }

    private static FixedAssetItem Asset() => new(Guid.NewGuid(), "TER-01", "Terreno", true,
        new DateOnly(2026, 1, 1), 1000m, 100m, 0, 900m, 0m, "1501", "1591", "5101", "7101", "6101",
        null, 0m, false);

    private static FixedAssetsViewModel CreateViewModel(Func<HttpRequestMessage, HttpResponseMessage> responder, bool canManage = true)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Empresa ficticia");
        session.SetTenantDetails(canManage
            ? ["accounting.fixed-assets.write", "accounting.fixed-assets.post", "accounting.fixed-assets.reconcile", "accounting.fixed-assets.reverse"]
            : [], ["accounting"]);
        var api = new ErpApiClient(new HttpClient(new StubHandler(responder)) { BaseAddress = new Uri("https://api.test/") });
        return new FixedAssetsViewModel(new FixedAssetsApi(api), session);
    }

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T value) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
