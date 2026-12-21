using System.Net;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Controls;
using ERP.Frontend.Shared.Session;
using static ERP.UnitTests.Frontend.InventoryFrontendTests;

namespace ERP.UnitTests.Frontend;

public sealed class LossPreventionFrontendTests
{
    private static readonly Guid VaccineId = Guid.Parse("0195a000-0000-7000-8000-0000000000a1");
    private static readonly Guid VaccineLotId = Guid.Parse("0195a000-0000-7000-8000-0000000000b1");
    private static readonly Guid PumpId = Guid.Parse("0195a000-0000-7000-8000-0000000000a2");

    private static readonly string Report = $$"""
        {
          "summary": { "asOf": "2026-12-21", "valueAtRisk": 128.81, "expiredValue": 0, "idleValue": 336, "recoverableAmount": 115.5, "lotsAtRisk": 2, "activePromotions": 0 },
          "expiringLots": [
            { "lotId": "{{VaccineLotId}}", "productId": "{{VaccineId}}", "sku": "AGRO-VACRAB", "productName": "Vacuna antirrábica canina",
              "warehouseId": "{{Guid.NewGuid()}}", "warehouseName": "Matriz", "lotCode": "VR-2601", "expirationDate": "2026-12-30",
              "daysToExpire": 9, "quantity": 20, "unitCost": 3.4, "regularPrice": 6, "dailySales": 0.08, "projectedSold": 0.75,
              "quantityAtRisk": 19.25, "valueAtRisk": 65.45, "severity": 4, "recommendedDiscountPercent": 25, "recommendedPrice": 4.5,
              "maxDiscountWithoutLoss": 43, "recoverableAmount": 86.63, "recommendation": "Póngalo en oferta con 25 %.", "activePromotionId": null },
            { "lotId": "{{Guid.NewGuid()}}", "productId": "{{Guid.NewGuid()}}", "sku": "AGRO-IVERM", "productName": "Ivermectina 1 %",
              "warehouseId": "{{Guid.NewGuid()}}", "warehouseName": "Matriz", "lotCode": "IV-2601", "expirationDate": "2027-01-14",
              "daysToExpire": 24, "quantity": 18, "unitCost": 4.8, "regularPrice": 8.5, "dailySales": 0.2, "projectedSold": 4.8,
              "quantityAtRisk": 13.2, "valueAtRisk": 63.36, "severity": 3, "recommendedDiscountPercent": 25, "recommendedPrice": 6.375,
              "maxDiscountWithoutLoss": 43, "recoverableAmount": 84.15, "recommendation": "Póngalo en oferta.", "activePromotionId": "{{Guid.NewGuid()}}" }
          ],
          "idleStock": [
            { "productId": "{{PumpId}}", "sku": "AGRO-BOMBA", "productName": "Bomba de mochila 20 L", "quantity": 12, "unitCost": 28,
              "value": 336, "lastSaleDate": null, "daysWithoutSales": 9999, "regularPrice": 45, "recommendedDiscountPercent": 15,
              "recommendedPrice": 38.25, "recommendation": "Nunca se ha vendido.", "activePromotionId": null }
          ],
          "commercialDates": [
            { "name": "Carnaval", "date": "2027-02-08", "daysAway": 49, "tip": "Feriado largo.",
              "candidates": [ { "productId": "{{PumpId}}", "sku": "AGRO-BOMBA", "productName": "Bomba de mochila 20 L", "quantity": 12, "daysOfStock": null, "value": 336, "recommendedDiscountPercent": 15 } ] }
          ]
        }
        """;

    private static string Preview(decimal discount, string validTo = "2026-12-29") => $$"""
        { "productId": "{{VaccineId}}", "sku": "AGRO-VACRAB", "productName": "Vacuna antirrábica canina", "name": "Oferta Vacuna",
          "reason": "Lote por vencer", "regularPrice": 6, "discountPercent": {{Inv(discount)}}, "offerPrice": {{Inv(6m * (1 - discount / 100m))}},
          "unitCost": 3.4, "marginPerUnit": {{Inv(6m * (1 - discount / 100m) - 3.4m)}}, "validFrom": "2026-12-21", "validTo": "{{validTo}}",
          "lotId": "{{VaccineLotId}}", "isValid": true, "problem": null }
        """;

    private static string Inv(decimal value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private sealed class Backend
    {
        public List<(string Method, string Path, string? Body)> Calls { get; } = [];

        public bool AssistantEnabled { get; init; } = true;

        public HttpResponseMessage Respond(HttpRequestMessage req)
        {
            var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            var path = req.RequestUri!.AbsolutePath;
            Calls.Add((req.Method.Method, path, body));
            return path switch
            {
                "/api/v1/loss-prevention" => Json(HttpStatusCode.OK, Report),
                "/api/v1/promotions" when req.Method == HttpMethod.Get => Json(HttpStatusCode.OK, "[]"),
                "/api/v1/promotions/preview" => Json(HttpStatusCode.OK, Preview(25m)),
                "/api/v1/promotions" => Json(HttpStatusCode.Created, $$"""
                    { "id": "{{Guid.NewGuid()}}", "productId": "{{VaccineId}}", "sku": "AGRO-VACRAB", "productName": "Vacuna antirrábica canina",
                      "name": "Oferta Vacuna", "reason": "x", "discountPercent": 25, "unitPrice": 4.5, "regularPrice": 6,
                      "validFrom": "2026-12-21", "validTo": "2026-12-29", "isActive": true, "isEffectiveToday": true, "createdAtUtc": "2026-12-21T15:00:00Z" }
                    """),
                "/api/v1/assistant/status" => Json(HttpStatusCode.OK,
                    $$"""{ "enabled": {{(AssistantEnabled ? "true" : "false")}}, "model": "llama-3.3-70b-versatile", "message": "{{(AssistantEnabled ? "Listo" : "Orvi no está configurado")}}" }"""),
                "/api/v1/assistant/chat" => Json(HttpStatusCode.OK, $$"""
                    { "reply": "La vacuna antirrábica vence en 9 días y no alcanza a venderse. Te propongo 30 % hasta el 28/12/2026.",
                      "proposals": [ {{Preview(30m, "2026-12-28")}} ], "toolsUsed": ["ver_riesgos_de_perdida", "proponer_oferta"] }
                    """),
                _ => Json(HttpStatusCode.NotFound, "{}"),
            };
        }
    }

    private static LossPreventionViewModel CreateViewModel(Backend backend, params string[] permissions)
    {
        var session = new SessionState();
        session.SignIn("ana.admin@demo.local");
        session.SelectTenant(Guid.NewGuid(), "Agro Demo");
        session.SetTenantDetails(permissions, ["inventory"]);
        var handler = new SessionHeadersHandler(session) { InnerHandler = new StubHandler(backend.Respond) };
        var api = new ErpApiClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") });
        return new LossPreventionViewModel(new LossPreventionApi(api), session);
    }

    private static readonly string[] Everything = ["inventory.losses.read", "inventory.promotions.manage", "assistant.use"];

    [Fact]
    public Task Panel_muestra_riesgos_y_una_recomendacion_se_confirma_como_oferta() => HeadlessUi.RunAsync(async () =>
    {
        var backend = new Backend();
        var vm = CreateViewModel(backend, Everything);
        var window = HeadlessUi.Show(new LossPreventionView { DataContext = vm });
        await HeadlessUi.WaitUntilAsync(() => vm.ExpiringLots.Count == 2 && !vm.IsBusy);
        HeadlessUi.Render(window);

        List<string?> Visible() => window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();

        // Una sección a la vez: arranca en los lotes por vencer, con el conteo de cada pestaña.
        var texts = Visible();
        Assert.Contains("USD 128,81", texts);
        Assert.Contains("Vacuna antirrábica canina", texts);
        Assert.Contains("Crítico", texts);
        Assert.Contains("En oferta", texts);
        Assert.DoesNotContain("Nunca", texts);
        Assert.Equal("Mercadería quieta (1)", vm.IdleTabLabel);

        vm.ShowSectionCommand.Execute(LossPreventionViewModel.IdleSection);
        HeadlessUi.Render(window);
        Assert.Contains("Nunca", Visible());
        Assert.DoesNotContain("Vacuna antirrábica canina", Visible());

        vm.ShowSectionCommand.Execute(LossPreventionViewModel.DatesSection);
        HeadlessUi.Render(window);
        Assert.Contains("Carnaval", Visible());

        // Orvi se abre a pedido como panel lateral, sin ocupar espacio mientras está cerrado.
        Assert.False(vm.ShowChat);
        Assert.True(vm.ShowChatLauncher);
        vm.ToggleChatCommand.Execute(null);
        HeadlessUi.Render(window);
        Assert.True(vm.ShowChat);
        Assert.Contains(window.GetVisualDescendants().OfType<OrviAvatar>(), o => o.IsEffectivelyVisible && o.Bounds.Width >= 40);
        vm.ShowSectionCommand.Execute(LossPreventionViewModel.ExpiringSection);

        // La vacuna tiene acción; la ivermectina ya está en oferta y no la ofrece de nuevo.
        Assert.True(vm.ExpiringLots[0].CanOffer);
        Assert.False(vm.ExpiringLots[1].CanOffer);

        await vm.OfferForLotCommand.ExecuteAsync(vm.ExpiringLots[0]);
        Assert.True(vm.IsOfferOpen);
        Assert.Equal("25", vm.DraftDiscount);
        Assert.NotNull(vm.DraftPreview);
        Assert.Contains(backend.Calls, c => c.Path == "/api/v1/promotions/preview" && c.Body!.Contains(VaccineLotId.ToString(), StringComparison.Ordinal));
        HeadlessUi.Render(window);

        await vm.ConfirmOfferCommand.ExecuteAsync(null);
        Assert.False(vm.IsOfferOpen);
        Assert.Contains("Oferta creada", vm.SuccessMessage, StringComparison.Ordinal);
        Assert.Contains(backend.Calls, c => c.Method == "POST" && c.Path == "/api/v1/promotions");
        window.Close();
    });

    [Fact]
    public Task Descuento_invalido_no_llama_al_servidor() => HeadlessUi.RunAsync(async () =>
    {
        var backend = new Backend();
        var vm = CreateViewModel(backend, Everything);
        await HeadlessUi.WaitUntilAsync(() => vm.ExpiringLots.Count == 2 && !vm.IsBusy);
        await vm.OfferForIdleCommand.ExecuteAsync(vm.IdleStock[0]);

        vm.DraftDiscount = "95";
        var before = backend.Calls.Count;
        await vm.ConfirmOfferCommand.ExecuteAsync(null);

        Assert.Equal("El descuento debe estar entre 1 y 90 %.", vm.DraftError);
        Assert.Equal(before, backend.Calls.Count);
        Assert.True(vm.IsOfferOpen);
    });

    [Fact]
    public Task Orvi_responde_y_su_propuesta_se_abre_para_confirmar() => HeadlessUi.RunAsync(async () =>
    {
        var backend = new Backend();
        var vm = CreateViewModel(backend, Everything);
        var window = HeadlessUi.Show(new LossPreventionView { DataContext = vm });
        await HeadlessUi.WaitUntilAsync(() => vm.ExpiringLots.Count == 2 && !vm.IsBusy && vm.Chat.CanType);

        await vm.Chat.UseSuggestionCommand.ExecuteAsync(vm.Chat.Suggestions[0]);

        Assert.Equal(3, vm.Chat.Messages.Count);
        var reply = vm.Chat.Messages[^1];
        Assert.True(reply.IsOrvi);
        var proposal = Assert.Single(reply.Proposals);
        var chatCall = backend.Calls.Single(c => c.Path == "/api/v1/assistant/chat");
        Assert.Contains("perder plata", chatCall.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Soy Orvi", chatCall.Body, StringComparison.Ordinal);
        HeadlessUi.Render(window);

        vm.ToggleChatCommand.Execute(null);
        vm.Chat.ReviewCommand.Execute(proposal);
        Assert.True(vm.IsOfferOpen);
        Assert.False(vm.ShowChat);
        Assert.Equal("30", vm.DraftDiscount);
        Assert.Equal(new DateTime(2026, 12, 28), vm.DraftValidTo);
        Assert.Same(proposal, vm.DraftPreview);

        vm.Chat.ClearCommand.Execute(null);
        Assert.Single(vm.Chat.Messages);
        window.Close();
    });

    [Fact]
    public Task Sin_credencial_el_chat_explica_que_no_esta_configurado() => HeadlessUi.RunAsync(async () =>
    {
        var backend = new Backend { AssistantEnabled = false };
        var vm = CreateViewModel(backend, Everything);
        await HeadlessUi.WaitUntilAsync(() => vm.Chat.StatusMessage is not null);

        Assert.False(vm.Chat.CanType);
        await vm.Chat.UseSuggestionCommand.ExecuteAsync(vm.Chat.Suggestions[0]);
        Assert.DoesNotContain(backend.Calls, c => c.Path == "/api/v1/assistant/chat");
    });

    [Fact]
    public Task Sin_permiso_de_ofertas_ni_chat_solo_se_consulta() => HeadlessUi.RunAsync(async () =>
    {
        var backend = new Backend();
        var vm = CreateViewModel(backend, "inventory.losses.read");
        await HeadlessUi.WaitUntilAsync(() => vm.ExpiringLots.Count == 2 && !vm.IsBusy);

        Assert.False(vm.CanManage);
        Assert.False(vm.CanChat);
        Assert.DoesNotContain(backend.Calls, c => c.Path.StartsWith("/api/v1/assistant", StringComparison.Ordinal));
    });
}
