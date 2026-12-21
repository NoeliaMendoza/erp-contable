using System.Text.Json;
using ERP.BuildingBlocks.Tenancy;
using ERP.Modules.Assistant;
using ERP.Modules.Assistant.Services;
using ERP.Modules.Inventory.Contracts;
using Microsoft.Extensions.Configuration;

namespace ERP.UnitTests.Assistant;

public sealed class AssistantToolsTests
{
    private static readonly Guid ProductId = Guid.NewGuid();

    private sealed class FakeTenant(params string[] permissions) : ITenantContext
    {
        public Guid? UserId { get; } = Guid.NewGuid();

        public Guid? TenantId { get; } = Guid.NewGuid();

        public IReadOnlySet<string> Permissions { get; } = permissions.ToHashSet(StringComparer.Ordinal);
    }

    private sealed class FakeAdvisor : ILossPreventionAdvisor
    {
        public CreatePromotionRequest? LastPreview { get; private set; }

        public Task<LossPreventionReport> GetReportAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new LossPreventionReport(
                new LossPreventionSummary(new DateOnly(2026, 12, 21), 120m, 0m, 336m, 80m, 2, 0), [], [], []));

        public Task<IReadOnlyList<ProductLookup>> FindProductsAsync(string term, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProductLookup>>([new ProductLookup(ProductId, "AGRO-IVERM", "Ivermectina 1 %", 8.5m, true)]);

        public Task<ProductSalesInsight> GetProductSalesAsync(Guid productId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PromotionPreview> PreviewPromotionAsync(CreatePromotionRequest request, CancellationToken cancellationToken)
        {
            LastPreview = request;
            var valid = request.DiscountPercent <= 43m;
            return Task.FromResult(new PromotionPreview(request.ProductId, "AGRO-IVERM", "Ivermectina 1 %", "Oferta Ivermectina 1 %",
                request.Reason ?? string.Empty, 8.5m, request.DiscountPercent, 8.5m * (1 - request.DiscountPercent / 100m), 4.8m, 1m,
                request.ValidFrom ?? new DateOnly(2026, 12, 21), request.ValidTo, request.LotId, valid,
                valid ? null : "El descuento máximo sin pérdida es 43 %."));
        }

        public Task<IReadOnlyList<PromotionSummary>> ListPromotionsAsync(bool activeOnly, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PromotionSummary>>([]);
    }

    private static Dictionary<string, JsonElement> Input(object value) =>
        JsonSerializer.SerializeToElement(value).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static readonly string[] AllPermissions = [AssistantTools.LossesRead, AssistantTools.PromotionsManage];

    [Fact]
    public async Task Sin_permiso_de_consulta_ninguna_herramienta_devuelve_datos()
    {
        var tools = new AssistantTools(new FakeAdvisor(), new FakeTenant());

        var outcome = await tools.RunAsync("ver_riesgos_de_perdida", Input(new { }), CancellationToken.None);

        Assert.True(outcome.IsError);
        Assert.Contains("permiso", outcome.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Informe_y_busqueda_devuelven_json_para_el_modelo()
    {
        var tools = new AssistantTools(new FakeAdvisor(), new FakeTenant(AllPermissions));

        var report = await tools.RunAsync("ver_riesgos_de_perdida", Input(new { }), CancellationToken.None);
        var search = await tools.RunAsync("buscar_producto", Input(new { texto = "iverm" }), CancellationToken.None);

        Assert.False(report.IsError);
        Assert.Contains("\"valueAtRisk\":120", report.Content, StringComparison.Ordinal);
        Assert.Contains(ProductId.ToString(), search.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Proponer_oferta_solo_prepara_la_propuesta_para_confirmar()
    {
        var advisor = new FakeAdvisor();
        var tools = new AssistantTools(advisor, new FakeTenant(AllPermissions));

        var outcome = await tools.RunAsync("proponer_oferta", Input(new
        {
            producto_id = ProductId.ToString(),
            descuento_porcentaje = 20,
            hasta = "2027-01-10",
            motivo = "Lote por vencer",
        }), CancellationToken.None);

        Assert.False(outcome.IsError);
        Assert.Contains("NO está creada", outcome.Content, StringComparison.Ordinal);
        var proposal = Assert.Single(tools.Proposals);
        Assert.Equal(20m, proposal.DiscountPercent);
        Assert.Equal(new DateOnly(2027, 1, 10), advisor.LastPreview!.ValidTo);
    }

    [Fact]
    public async Task Proponer_oferta_bajo_el_costo_vuelve_como_error_y_no_se_muestra()
    {
        var tools = new AssistantTools(new FakeAdvisor(), new FakeTenant(AllPermissions));

        var outcome = await tools.RunAsync("proponer_oferta", Input(new
        {
            producto_id = ProductId.ToString(),
            descuento_porcentaje = 60,
            hasta = "2027-01-10",
            motivo = "x",
        }), CancellationToken.None);

        Assert.True(outcome.IsError);
        Assert.Contains("43", outcome.Content, StringComparison.Ordinal);
        Assert.Empty(tools.Proposals);
    }

    [Fact]
    public async Task Sin_permiso_de_ofertas_no_se_propone_nada()
    {
        var tools = new AssistantTools(new FakeAdvisor(), new FakeTenant(AssistantTools.LossesRead));

        var outcome = await tools.RunAsync("proponer_oferta", Input(new
        {
            producto_id = ProductId.ToString(),
            descuento_porcentaje = 10,
            hasta = "2027-01-10",
            motivo = "x",
        }), CancellationToken.None);

        Assert.True(outcome.IsError);
        Assert.Empty(tools.Proposals);
    }

    [Theory]
    [InlineData("no-es-un-id", "2027-01-10")]
    [InlineData(null, "10/01/2027")]
    public async Task Entradas_invalidas_se_explican_al_modelo(string? productId, string until)
    {
        var tools = new AssistantTools(new FakeAdvisor(), new FakeTenant(AllPermissions));

        var outcome = await tools.RunAsync("proponer_oferta", Input(new
        {
            producto_id = productId ?? ProductId.ToString(),
            descuento_porcentaje = 10,
            hasta = until,
            motivo = "x",
        }), CancellationToken.None);

        Assert.True(outcome.IsError);
    }

    [Fact]
    public async Task Herramienta_desconocida_es_un_error_controlado()
    {
        var tools = new AssistantTools(new FakeAdvisor(), new FakeTenant(AllPermissions));

        var outcome = await tools.RunAsync("borrar_todo", Input(new { }), CancellationToken.None);

        Assert.True(outcome.IsError);
    }

    [Fact]
    public void Definiciones_tienen_nombres_unicos_y_esquema_de_objeto()
    {
        Assert.Equal(AssistantTools.Definitions.Count, AssistantTools.Definitions.Select(d => d.Name).Distinct().Count());
        Assert.All(AssistantTools.Definitions, d =>
        {
            var schema = JsonSerializer.SerializeToElement(d.Schema);
            Assert.Equal("object", schema.GetProperty("type").GetString());
            Assert.All(d.Required, r => Assert.True(schema.GetProperty("properties").TryGetProperty(r, out _)));
        });
    }

    [Fact]
    public void Configuracion_usa_el_modelo_por_defecto_y_se_puede_apagar()
    {
        var off = AssistantOptions.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Assistant:ApiKey"] = "clave-de-prueba",
            ["Assistant:Enabled"] = "false",
        }).Build());
        var on = AssistantOptions.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Assistant:ApiKey"] = "clave-de-prueba",
            ["Assistant:MaxToolRounds"] = "99",
        }).Build());

        Assert.False(off.Enabled);
        Assert.True(on.Enabled);
        Assert.Equal(AssistantOptions.DefaultModel, on.Model);
        Assert.Equal(8, on.MaxToolRounds);
    }
}
