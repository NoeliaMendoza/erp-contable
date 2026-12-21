using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.DbMigrator;
using ERP.Infrastructure.Tenancy;
using ERP.IntegrationTests.Infrastructure;
using ERP.Modules.Inventory.Contracts;
using ERP.Modules.Inventory.Dtos;
using ERP.Modules.Sales.Dtos;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.IntegrationTests.Api;

/// <summary>Asistente anti-pérdidas: lotes en riesgo, ofertas que respetan el costo y se aplican solas al vender.</summary>
[Collection(PostgresCollection.Name)]
public sealed class LossPreventionApiTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeZoneInfo Ecuador = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Ecuador).DateTime);

    [Fact]
    public async Task Lote_por_vencer_genera_recomendacion_y_la_oferta_confirmada_baja_el_precio_de_venta()
    {
        await using var api = new ErpApiFactory(db);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);
        using var pacifico = api.ClientFor(DevelopmentSeeder.BrunoEmail, DevelopmentSeeder.TenantPacificoId);
        using var consulta = api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);

        var unit = await CreateUnitAsync(andina);
        var product = await CreateLotProductAsync(andina, unit.Id, price: 10m, cost: 4m);
        var warehouse = (await andina.GetFromJsonAsync<List<WarehouseResponse>>("/api/v1/warehouses", Ct))!.Single(w => w.IsDefault);
        var lotCode = $"L-{ShortCode()}";
        await ReceiveLotAsync(api, warehouse.Id, product.Id, lotCode, Today.AddDays(10), 20m, 4m);

        // Sin ventas, todo el lote queda en riesgo; vence en 10 días: crítico, con 25 % sugerido (margen hasta 60 %).
        var report = await andina.GetFromJsonAsync<LossPreventionReport>("/api/v1/loss-prevention", Ct);
        var lot = report!.ExpiringLots.Single(l => l.LotCode == lotCode);
        Assert.Equal(LossRiskSeverity.Critical, lot.Severity);
        Assert.Equal(20m, lot.QuantityAtRisk);
        Assert.Equal(80m, lot.ValueAtRisk);
        Assert.Equal(25m, lot.RecommendedDiscountPercent);
        Assert.Equal(60m, lot.MaxDiscountWithoutLoss);
        Assert.Null(lot.ActivePromotionId);
        Assert.True(report.Summary.ValueAtRisk >= 80m);

        // La vista previa explica por qué un descuento bajo el costo no sirve; crear con ese descuento se rechaza.
        var belowCost = new CreatePromotionRequest(product.Id, 70m, Today.AddDays(9), LotId: lot.LotId);
        using var previewRes = await andina.PostAsJsonAsync("/api/v1/promotions/preview", belowCost, Ct);
        var preview = (await previewRes.Content.ReadFromJsonAsync<PromotionPreview>(Ct))!;
        Assert.False(preview.IsValid);
        Assert.Contains("60", preview.Problem, StringComparison.Ordinal);
        using var rejected = await andina.PostAsJsonAsync("/api/v1/promotions", belowCost, Ct);
        await AssertDomainErrorAsync(rejected, HttpStatusCode.UnprocessableEntity, "promotion_below_cost");

        // Solo lectura y otra empresa no pueden crear ofertas sobre este artículo.
        var valid = new CreatePromotionRequest(product.Id, 30m, Today.AddDays(9), Reason: "Lote por vencer", LotId: lot.LotId);
        using var readOnly = await consulta.PostAsJsonAsync("/api/v1/promotions", valid, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, readOnly.StatusCode);
        using var otherTenant = await pacifico.PostAsJsonAsync("/api/v1/promotions", valid, Ct);
        Assert.Equal(HttpStatusCode.NotFound, otherTenant.StatusCode);

        using var created = await andina.PostAsJsonAsync("/api/v1/promotions", valid, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var promotion = (await created.Content.ReadFromJsonAsync<PromotionSummary>(Ct))!;
        Assert.Equal(7m, promotion.UnitPrice);
        Assert.True(promotion.IsEffectiveToday);

        using var overlap = await andina.PostAsJsonAsync("/api/v1/promotions", valid with { DiscountPercent = 20m }, Ct);
        await AssertDomainErrorAsync(overlap, HttpStatusCode.Conflict, "promotion_overlaps");

        // La oferta vigente se aplica sola al cotizar la venta, aunque el cliente no tenga lista de precios.
        var customer = await CreateCustomerAsync(andina);
        var quoteUrl = $"/api/v1/sales/suggested-price?customerId={customer.Id:D}&productId={product.Id:D}&quantity=2";
        var quote = await andina.GetFromJsonAsync<SuggestedSalePriceResponse>(quoteUrl, Ct);
        Assert.Equal(7m, quote!.SuggestedUnitPrice);
        Assert.Equal(10m, quote.BaseProductPrice);
        Assert.Equal("OFERTA", quote.PriceListCode);

        // Después de la vigencia vuelve el precio normal.
        var later = await andina.GetFromJsonAsync<SuggestedSalePriceResponse>(
            $"{quoteUrl}&date={Today.AddDays(12):yyyy-MM-dd}", Ct);
        Assert.Equal(10m, later!.SuggestedUnitPrice);

        var afterOffer = await andina.GetFromJsonAsync<LossPreventionReport>("/api/v1/loss-prevention", Ct);
        Assert.Equal(promotion.Id, afterOffer!.ExpiringLots.Single(l => l.LotCode == lotCode).ActivePromotionId);
        var otherList = await pacifico.GetFromJsonAsync<List<PromotionSummary>>("/api/v1/promotions", Ct);
        Assert.DoesNotContain(otherList!, p => p.Id == promotion.Id);

        // Terminar la oferta devuelve el precio de ficha y la deja fuera del listado activo.
        using var cancelled = await andina.PostAsync($"/api/v1/promotions/{promotion.Id:D}/cancel", null, Ct);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var restored = await andina.GetFromJsonAsync<SuggestedSalePriceResponse>(quoteUrl, Ct);
        Assert.Equal(10m, restored!.SuggestedUnitPrice);
        Assert.Null(restored.PriceListCode);
        var active = await andina.GetFromJsonAsync<List<PromotionSummary>>("/api/v1/promotions", Ct);
        Assert.DoesNotContain(active!, p => p.Id == promotion.Id);
    }

    [Fact]
    public async Task Rol_de_consulta_ve_el_panel_y_el_asistente_avisa_si_no_esta_configurado()
    {
        await using var api = new ErpApiFactory(db);
        using var consulta = api.ClientFor(DevelopmentSeeder.CarlaEmail, DevelopmentSeeder.TenantPacificoId);
        using var andina = api.ClientFor(DevelopmentSeeder.AnaEmail, DevelopmentSeeder.TenantAndinaId);

        using var panel = await consulta.GetAsync("/api/v1/loss-prevention", Ct);
        Assert.Equal(HttpStatusCode.OK, panel.StatusCode);

        // El rol de consulta no conversa con Orvi.
        using var forbidden = await consulta.GetAsync("/api/v1/assistant/status", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var status = await andina.GetFromJsonAsync<JsonElement>("/api/v1/assistant/status", Ct);
        if (!status.GetProperty("enabled").GetBoolean())
        {
            using var chat = await andina.PostAsJsonAsync("/api/v1/assistant/chat",
                new { messages = new[] { new { role = "user", text = "¿Qué vence pronto?" } } }, Ct);
            await AssertDomainErrorAsync(chat, HttpStatusCode.UnprocessableEntity, "assistant_not_configured");
        }
    }

    private static async Task<UnitResponse> CreateUnitAsync(HttpClient client)
    {
        using var res = await client.PostAsJsonAsync("/api/v1/units", new SaveUnitRequest($"U{ShortCode()[..6]}", "Unidad prueba"), Ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<UnitResponse>(Ct))!;
    }

    private static async Task<ProductResponse> CreateLotProductAsync(HttpClient client, Guid unitId, decimal price, decimal cost)
    {
        var sku = $"AGRO-{ShortCode()}";
        using var res = await client.PostAsJsonAsync("/api/v1/products",
            new SaveProductRequest(sku, $"Vacuna {sku}", "Product", unitId, price, "ZeroRated", Cost: cost, TrackingMode: "Lot"), Ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<ProductResponse>(Ct))!;
    }

    private static async Task ReceiveLotAsync(
        ErpApiFactory api, Guid warehouseId, Guid productId, string lotCode, DateOnly expiration, decimal quantity, decimal unitCost)
    {
        await using var scope = api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantSession>().ConfirmTenant(DevelopmentSeeder.TenantAndinaId, []);
        var movements = scope.ServiceProvider.GetRequiredService<IInventoryMovementService>();
        var receiptId = Guid.CreateVersion7();
        await movements.RegisterAsync(new InventoryMovementRequest(
            $"purchases:receipt:{receiptId:D}",
            "purchases",
            "receipt",
            receiptId,
            warehouseId,
            InventoryMovementKind.Entrada,
            Today.AddDays(-30),
            [new InventoryMovementLine(productId, quantity, unitCost, [new InventoryLotAllocation(lotCode, quantity, expiration)])]), Ct);
    }

    private static async Task<CustomerResponse> CreateCustomerAsync(HttpClient client)
    {
        using var res = await client.PostAsJsonAsync("/api/v1/customers",
            new SaveCustomerRequest("05", GenerateCedula(), "Hacienda prueba", null, null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<CustomerResponse>(Ct))!;
    }

    private static string GenerateCedula()
    {
        var digits = new int[10];
        digits[0] = 1;
        digits[1] = 7;
        digits[2] = Random.Shared.Next(0, 6);
        for (var i = 3; i < 9; i++)
        {
            digits[i] = Random.Shared.Next(0, 10);
        }

        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            var w = digits[i] * (i % 2 == 0 ? 2 : 1);
            sum += w > 9 ? w - 9 : w;
        }

        digits[9] = (10 - sum % 10) % 10;
        return string.Concat(digits);
    }

    private static async Task AssertDomainErrorAsync(HttpResponseMessage response, HttpStatusCode expectedStatus, string expectedCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>(Ct);
        Assert.Equal(expectedCode, json!["code"].GetString());
    }

    private static string ShortCode() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
}
