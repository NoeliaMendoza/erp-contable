using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Modules.Assistant;
using ERP.Modules.Assistant.Services;
using ERP.Modules.Inventory.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ERP.UnitTests.Assistant;

public sealed class AssistantChatLoopTests
{
    private static readonly Guid ProductId = Guid.NewGuid();

    private sealed class Tenant : ITenantContext
    {
        public Guid? UserId { get; } = Guid.NewGuid();

        public Guid? TenantId { get; } = Guid.NewGuid();

        public IReadOnlySet<string> Permissions { get; } =
            new HashSet<string>([AssistantTools.LossesRead, AssistantTools.PromotionsManage]);
    }

    private sealed class Advisor : ILossPreventionAdvisor
    {
        public Task<LossPreventionReport> GetReportAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new LossPreventionReport(new LossPreventionSummary(new DateOnly(2026, 12, 21), 65m, 0m, 0m, 50m, 1, 0), [], [], []));

        public Task<IReadOnlyList<ProductLookup>> FindProductsAsync(string term, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProductLookup>>([]);

        public Task<ProductSalesInsight> GetProductSalesAsync(Guid productId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<PromotionPreview> PreviewPromotionAsync(CreatePromotionRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new PromotionPreview(request.ProductId, "AGRO-VACRAB", "Vacuna", "Oferta Vacuna", "x", 6m,
                request.DiscountPercent, 4.5m, 3.4m, 1.1m, new DateOnly(2026, 12, 21), request.ValidTo, null, true, null));

        public Task<IReadOnlyList<PromotionSummary>> ListPromotionsAsync(bool activeOnly, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PromotionSummary>>([]);
    }

    /// <summary>Servicio de IA simulado: devuelve las respuestas en orden y guarda cada petición.</summary>
    private sealed class FakeModel(params (HttpStatusCode Status, string Body)[] replies) : HttpMessageHandler
    {
        private int _next;

        public List<JsonObject> Requests { get; } = [];

        public List<string?> Authorization { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)) as JsonObject)!);
            Authorization.Add(request.Headers.Authorization?.ToString());
            var (status, body) = replies[Math.Min(_next++, replies.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static string ToolCall(string name, string arguments) => new JsonObject
    {
        ["choices"] = new JsonArray(new JsonObject
        {
            ["finish_reason"] = "tool_calls",
            ["message"] = new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = null,
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = "call_1",
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments },
                }),
            },
        }),
    }.ToJsonString();

    private static string Text(string text) =>
        $$"""{ "choices": [ { "finish_reason": "stop", "message": { "role": "assistant", "content": {{System.Text.Json.JsonSerializer.Serialize(text)}} } } ] }""";

    private static (AssistantService Service, FakeModel Model) Create(params (HttpStatusCode, string)[] replies)
    {
        var options = new AssistantOptions(true, AssistantOptions.DefaultBaseUrl, AssistantOptions.DefaultModel, "clave-de-prueba", 4);
        var fake = new FakeModel(replies);
        var client = new ChatModelClient(new HttpClient(fake) { BaseAddress = new Uri(options.BaseUrl + "/") }, options);
        var service = new AssistantService(client, options, new AssistantTools(new Advisor(), new Tenant()), TimeProvider.System,
            NullLogger<AssistantService>.Instance);
        return (service, fake);
    }

    private static ChatRequest Ask(string text) => new([new ChatTurn("user", text)]);

    [Fact]
    public async Task Bucle_ejecuta_la_herramienta_y_devuelve_la_respuesta_con_la_propuesta()
    {
        var args = $$"""{"producto_id":"{{ProductId}}","descuento_porcentaje":25,"hasta":"2026-12-29","motivo":"Vence pronto"}""";
        var (service, model) = Create(
            (HttpStatusCode.OK, ToolCall("proponer_oferta", args)),
            (HttpStatusCode.OK, Text("Te propongo 25 % en la vacuna. Confírmala con el botón.")));

        var response = await service.ChatAsync(Ask("¿Qué pongo en oferta?"), TestContext.Current.CancellationToken);

        Assert.Equal("Te propongo 25 % en la vacuna. Confírmala con el botón.", response.Reply);
        Assert.Equal(["proponer_oferta"], response.ToolsUsed);
        Assert.Equal(25m, Assert.Single(response.Proposals).DiscountPercent);

        // Segunda petición: historial con el mensaje del asistente (tool_calls) y el resultado de la herramienta.
        Assert.Equal(2, model.Requests.Count);
        var second = model.Requests[1]["messages"]!.AsArray();
        Assert.Equal("system", second[0]!["role"]!.GetValue<string>());
        Assert.Equal("assistant", second[^2]!["role"]!.GetValue<string>());
        Assert.NotNull(second[^2]!["tool_calls"]);
        Assert.Equal("tool", second[^1]!["role"]!.GetValue<string>());
        Assert.Equal("call_1", second[^1]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal(AssistantOptions.DefaultModel, model.Requests[0]["model"]!.GetValue<string>());
        Assert.Equal(5, model.Requests[0]["tools"]!.AsArray().Count);
        Assert.Equal("Bearer clave-de-prueba", model.Authorization[0]);
    }

    [Fact]
    public async Task Argumentos_invalidos_vuelven_al_modelo_como_error()
    {
        var (service, model) = Create(
            (HttpStatusCode.OK, ToolCall("ver_riesgos_de_perdida", "{no es json")),
            (HttpStatusCode.OK, Text("Listo.")));

        var response = await service.ChatAsync(Ask("Hola"), TestContext.Current.CancellationToken);

        Assert.Equal("Listo.", response.Reply);
        var toolMessage = model.Requests[1]["messages"]!.AsArray()[^1]!;
        Assert.StartsWith("ERROR:", toolMessage["content"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Limite_gratuito_se_explica_en_espanol()
    {
        var (service, _) = Create((HttpStatusCode.TooManyRequests, """{"error":{"message":"rate limit"}}"""));

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.ChatAsync(Ask("Hola"), TestContext.Current.CancellationToken));

        Assert.Equal("assistant_unavailable", ex.Code);
        Assert.Contains("límite gratuito", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bucle_sin_fin_se_corta_con_un_mensaje()
    {
        var (service, model) = Create((HttpStatusCode.OK, ToolCall("ver_ofertas_activas", "{}")));

        var response = await service.ChatAsync(Ask("Hola"), TestContext.Current.CancellationToken);

        Assert.Contains("demasiados pasos", response.Reply, StringComparison.Ordinal);
        Assert.Equal(4, model.Requests.Count);
    }

    [Fact]
    public async Task Historial_debe_terminar_en_una_pregunta()
    {
        var (service, _) = Create((HttpStatusCode.OK, Text("x")));

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.ChatAsync(
            new ChatRequest([new ChatTurn("user", "Hola"), new ChatTurn("assistant", "¿Sí?")]), TestContext.Current.CancellationToken));

        Assert.Equal("assistant_message_required", ex.Code);
    }

    [Fact]
    public void Argumentos_como_objeto_tambien_se_aceptan()
    {
        var reply = ChatModelClient.Parse("""
            { "choices": [ { "finish_reason": "tool_calls", "message": { "role": "assistant", "content": "",
              "tool_calls": [ { "id": "a", "function": { "name": "buscar_producto", "arguments": { "texto": "vacuna" } } } ] } } ] }
            """);

        var call = Assert.Single(reply.ToolCalls);
        Assert.Null(call.ArgumentsError);
        Assert.Equal("vacuna", call.Arguments["texto"].GetString());
    }

    [Fact]
    public void Servidor_local_no_necesita_clave_y_uno_en_internet_si()
    {
        AssistantOptions Options(params (string, string?)[] values) => AssistantOptions.From(
            new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2))).Build());

        var local = Options(("Assistant:BaseUrl", "http://localhost:11434/v1"), ("Assistant:Model", "qwen2.5:7b"));
        Assert.True(local.Enabled);
        Assert.Equal("qwen2.5:7b", local.Model);

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROQ_API_KEY")))
        {
            Assert.False(Options().Enabled);
        }
    }
}
