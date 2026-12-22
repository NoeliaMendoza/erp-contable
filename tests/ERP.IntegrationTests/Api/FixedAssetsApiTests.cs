using System.Net;
using System.Net.Http.Json;
using ERP.DbMigrator;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Accounting.Contracts;
using ERP.Modules.Accounting.Dtos;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.IntegrationTests.Api;

[Collection(PostgresCollection.Name)]
public sealed class FixedAssetsApiTests(PostgresFixture db) : IAsyncLifetime
{
    private const string Route = "/api/v1/accounting/fixed-assets";
    private ErpApiFactory _api = null!;
    private HttpClient _ana = null!;
    private HttpClient _bruno = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await AccountingSchemaPrerequisite.RequireAsync(db, Ct);
        _api = new ErpApiFactory(db);
        _ana = _api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        _bruno = _api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, 2047, Ct);
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_bruno, 2047, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _ana.Dispose();
        _bruno.Dispose();
        await _api.DisposeAsync();
    }

    [Fact]
    public async Task Depreciacion_lineal_respeta_residual_y_no_supera_valor_depreciable()
    {
        var asset = await CreateAssetAsync(_ana, acquisition: new DateOnly(2047, 1, 15), cost: 1_000m, residual: 100m, life: 3);
        var february = await PreviewAsync(_ana, 2047, 2);
        Assert.Equal(300m, Assert.Single(february, x => x.AssetId == asset.Id).Amount);

        var first = await PostDepreciationAsync(_ana, asset.Id, 2047, 2);
        var retry = await PostDepreciationAsync(_ana, asset.Id, 2047, 2);
        Assert.Equal(first.Id, retry.Id);
        Assert.Equal(first.JournalEntryId, retry.JournalEntryId);
        Assert.DoesNotContain(await PreviewAsync(_ana, 2047, 2), x => x.AssetId == asset.Id);

        await PostDepreciationAsync(_ana, asset.Id, 2047, 3);
        await PostDepreciationAsync(_ana, asset.Id, 2047, 4);
        Assert.DoesNotContain(await PreviewAsync(_ana, 2047, 5), x => x.AssetId == asset.Id);
        var detail = await _ana.GetFromJsonAsync<IReadOnlyList<AssetDepreciationResponse>?>($"{Route}/depreciation?year=2047&month=4", Ct);
        Assert.Equal(300m, Assert.Single(detail!).Amount);
    }

    [Fact]
    public async Task Terreno_no_aparece_en_preview_y_empresa_no_accede_al_activo_de_otra()
    {
        var land = await CreateAssetAsync(_bruno, acquisition: new DateOnly(2047, 1, 1), cost: 20_000m, residual: 0m, life: 0, isLand: true);
        Assert.Empty(await PreviewAsync(_bruno, 2047, 2));

        using var foreign = await _ana.GetAsync($"{Route}/{land.Id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [Fact]
    public async Task Usuario_sin_permiso_no_consulta_auxiliar_de_activos()
    {
        using var reader = _api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        using var response = await reader.PostAsJsonAsync($"{Route}/{Guid.NewGuid()}/depreciation/2048/2", new { }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Periodo_cerrado_bloquea_contabilizacion_de_depreciacion()
    {
        var asset = await CreateAssetAsync(_ana, acquisition: new DateOnly(2048, 1, 1), cost: 1_200m, residual: 0m, life: 12);
        using var createPeriod = await _ana.PostAsJsonAsync("/api/v1/accounting/periods", new { year = 2048, month = 2 }, Ct);
        createPeriod.EnsureSuccessStatusCode();
        var period = (await createPeriod.Content.ReadFromJsonAsync<AccountingPeriodResponse>(Ct))!;
        using var close = await _ana.PostAsJsonAsync($"/api/v1/accounting/periods/{period.Id}/close", new { reason = "prueba activos" }, Ct);
        close.EnsureSuccessStatusCode();

        using var response = await _ana.PostAsJsonAsync($"{Route}/{asset.Id}/depreciation/2048/2", new { }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Baja_calcula_utilidad_o_perdida_es_idempotente_y_se_puede_reversar()
    {
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, 2050, Ct);
        var cashCode = await CreateAccountAsync(_ana, "1001");
        using var cashMap = await _ana.PutAsJsonAsync("/api/v1/accounting/posting-accounts/Cash",
            new AssignPostingAccountRequest(cashCode), Ct);
        cashMap.EnsureSuccessStatusCode();

        var gainAsset = await CreateAssetAsync(_ana, new DateOnly(2050, 1, 1), 1_000m, 100m, 3);
        await PostDepreciationAsync(_ana, gainAsset.Id, 2050, 2);
        var operationId = Guid.NewGuid();
        var request = new DisposeFixedAssetRequest(operationId, new DateOnly(2050, 3, 12), "Venta", 800m);
        using var first = await _ana.PostAsJsonAsync($"{Route}/{gainAsset.Id}/disposals", request, Ct);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var gain = (await first.Content.ReadFromJsonAsync<FixedAssetDisposalResponse>(Ct))!;
        Assert.Equal(100m, gain.GainOrLoss);
        Assert.NotEqual(Guid.Empty, gain.JournalEntryId);

        using var retry = await _ana.PostAsJsonAsync($"{Route}/{gainAsset.Id}/disposals", request, Ct);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal(gain.Id, (await retry.Content.ReadFromJsonAsync<FixedAssetDisposalResponse>(Ct))!.Id);

        var lossAsset = await CreateAssetAsync(_ana, new DateOnly(2050, 1, 1), 1_000m, 100m, 3);
        await PostDepreciationAsync(_ana, lossAsset.Id, 2050, 2);
        using var lossResponse = await _ana.PostAsJsonAsync($"{Route}/{lossAsset.Id}/disposals",
            new DisposeFixedAssetRequest(Guid.NewGuid(), new DateOnly(2050, 3, 12), "Venta con descuento", 600m), Ct);
        Assert.Equal(HttpStatusCode.Created, lossResponse.StatusCode);
        var loss = (await lossResponse.Content.ReadFromJsonAsync<FixedAssetDisposalResponse>(Ct))!;
        Assert.Equal(-100m, loss.GainOrLoss);

        using var reversed = await _ana.PostAsJsonAsync($"{Route}/disposals/{gain.Id}/reverse",
            new ReverseFixedAssetOperationRequest(new DateOnly(2050, 3, 20), "Reverso de prueba"), Ct);
        Assert.Equal(HttpStatusCode.OK, reversed.StatusCode);
        Assert.True((await reversed.Content.ReadFromJsonAsync<FixedAssetDisposalResponse>(Ct))!.IsReversed);
    }

    [Fact]
    public async Task Conciliacion_muestra_cuadre_y_diferencia_frente_al_mayor()
    {
        await AccountingSchemaPrerequisite.EnsureOpenYearAsync(_ana, 2051, Ct);
        var asset = await CreateAssetAsync(_ana, new DateOnly(2051, 1, 1), 1_000m, 100m, 12);
        var contra = await CreateAccountAsync(_ana, "3901");
        await PostAssetJournalAsync(asset.AssetAccountCode, contra, 1_000m, "Reconocimiento del activo");

        var balanced = await ReconcileAsync();
        var balancedRow = Assert.Single(balanced, row => row.AccountCode == asset.AssetAccountCode);
        Assert.Equal(0m, balancedRow.Difference);

        await PostAssetJournalAsync(asset.AssetAccountCode, contra, 50m, "Diferencia deliberada");
        var mismatched = await ReconcileAsync();
        var mismatchRow = Assert.Single(mismatched, row => row.AccountCode == asset.AssetAccountCode);
        Assert.Equal(1_000m, mismatchRow.AuxiliaryBalance);
        Assert.Equal(1_050m, mismatchRow.LedgerBalance);
        Assert.Equal(-50m, mismatchRow.Difference);
    }

    private static async Task<FixedAssetResponse> CreateAssetAsync(HttpClient client, DateOnly acquisition,
        decimal cost, decimal residual, int life, bool isLand = false)
    {
        var assetCode = await CreateAccountAsync(client, "1501");
        var accumulatedCode = await CreateAccountAsync(client, "1591");
        var expenseCode = await CreateAccountAsync(client, "5101");
        var gainCode = await CreateAccountAsync(client, "7101");
        var lossCode = await CreateAccountAsync(client, "6101");
        using var response = await client.PostAsJsonAsync(Route, new SaveFixedAssetRequest(
            "ACT" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), "Activo prueba", isLand,
            acquisition, cost, residual, life, assetCode, accumulatedCode, expenseCode, gainCode, lossCode, null), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<FixedAssetResponse>(Ct))!;
    }

    private static async Task<string> CreateAccountAsync(HttpClient client, string prefix)
    {
        var code = prefix + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        using var response = await client.PostAsJsonAsync("/api/v1/accounts",
            new SaveAccountRequest(code, "Cuenta de activo", "Asset", "Debit", null, true), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AccountResponse>(Ct))!.Code;
    }

    private static async Task<IReadOnlyList<AssetDepreciationPreview>> PreviewAsync(HttpClient client, int year, int month) =>
        (await client.GetFromJsonAsync<IReadOnlyList<AssetDepreciationPreview>>($"{Route}/depreciation/preview?year={year}&month={month}", Ct))!;

    private static async Task<AssetDepreciationResponse> PostDepreciationAsync(HttpClient client, Guid asset, int year, int month)
    {
        using var response = await client.PostAsJsonAsync($"{Route}/{asset}/depreciation/{year}/{month}", new { }, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AssetDepreciationResponse>(Ct))!;
    }

    private async Task<PostingResult> PostAssetJournalAsync(string debit, string credit, decimal amount, string description)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        return await scope.ServiceProvider.GetRequiredService<IAccountingPostingService>().PostAsync(
            new PostingRequest("asset-reconcile:" + Guid.NewGuid().ToString("N"), "sales", "invoice",
                Guid.CreateVersion7(), new DateOnly(2051, 1, 15), description,
                [new(debit, amount, 0m), new(credit, 0m, amount)]), Ct);
    }

    private async Task<IReadOnlyList<FixedAssetReconciliationResponse>> ReconcileAsync() =>
        (await _ana.GetFromJsonAsync<IReadOnlyList<FixedAssetReconciliationResponse>>($"{Route}/reconciliation", Ct))!;
}
