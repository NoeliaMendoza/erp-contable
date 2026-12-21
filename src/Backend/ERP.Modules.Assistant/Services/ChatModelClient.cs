using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ERP.Modules.Assistant.Services;

/// <summary>Una llamada a herramienta pedida por el modelo.</summary>
public sealed record ModelToolCall(string Id, string Name, IReadOnlyDictionary<string, JsonElement> Arguments, string? ArgumentsError);

/// <summary>Respuesta del modelo: texto final o herramientas por ejecutar. <see cref="AssistantMessage"/> se reenvía tal cual.</summary>
public sealed record ModelReply(string? Text, IReadOnlyList<ModelToolCall> ToolCalls, string FinishReason, JsonObject AssistantMessage);

/// <summary>El servicio del modelo respondió con un error o no se pudo contactar.</summary>
public sealed class ChatModelException(string message, int? status = null, Exception? inner = null) : Exception(message, inner)
{
    public int? Status { get; } = status;
}

/// <summary>
/// Cliente mínimo de <c>POST /chat/completions</c> en el formato compatible con OpenAI. Sirve igual para Groq (por
/// defecto), Google Gemini, OpenRouter u Ollama: solo cambian <c>Assistant:BaseUrl</c> y <c>Assistant:Model</c>.
/// </summary>
public sealed class ChatModelClient(HttpClient http, AssistantOptions options)
{
    public async Task<ModelReply> CompleteAsync(JsonArray messages, JsonArray tools, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["messages"] = messages.DeepClone(),
            ["tools"] = tools.DeepClone(),
            ["tool_choice"] = "auto",
            ["temperature"] = 0.2,
            ["max_tokens"] = 1500,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions") { Content = JsonContent.Create(body) };
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ChatModelException("No se pudo contactar al servicio de IA.", null, ex);
        }

        using (response)
        {
            var raw = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new ChatModelException($"El servicio de IA respondió {(int)response.StatusCode}: {Trim(raw)}", (int)response.StatusCode);
            }

            return Parse(raw);
        }
    }

    internal static ModelReply Parse(string raw)
    {
        var root = JsonNode.Parse(raw) as JsonObject ?? throw new ChatModelException("Respuesta vacía del servicio de IA.");
        var choice = root["choices"]?[0] as JsonObject ?? throw new ChatModelException("La respuesta no trae opciones.");
        var message = choice["message"] as JsonObject ?? throw new ChatModelException("La respuesta no trae mensaje.");
        var finish = choice["finish_reason"]?.GetValue<string>() ?? "stop";

        var calls = new List<ModelToolCall>();
        if (message["tool_calls"] is JsonArray toolCalls)
        {
            foreach (var node in toolCalls.OfType<JsonObject>())
            {
                var id = node["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
                var name = node["function"]?["name"]?.GetValue<string>() ?? string.Empty;
                var (args, error) = ParseArguments(node["function"]?["arguments"]);
                calls.Add(new ModelToolCall(id, name, args, error));
            }
        }

        // El mensaje del asistente vuelve al historial tal como llegó (con sus tool_calls) para que el modelo lo reconozca.
        var assistant = new JsonObject { ["role"] = "assistant", ["content"] = message["content"]?.DeepClone() };
        if (message["tool_calls"] is JsonArray original && original.Count > 0)
        {
            assistant["tool_calls"] = original.DeepClone();
        }

        return new ModelReply(message["content"]?.GetValue<string>(), calls, finish, assistant);
    }

    /// <summary>Los argumentos llegan como texto JSON (OpenAI, Groq) o como objeto (algunos servidores, como Ollama).</summary>
    private static (IReadOnlyDictionary<string, JsonElement> Args, string? Error) ParseArguments(JsonNode? node)
    {
        try
        {
            var element = node switch
            {
                null => JsonDocument.Parse("{}").RootElement,
                JsonValue v when v.TryGetValue<string>(out var text) => JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text).RootElement,
                _ => JsonDocument.Parse(node.ToJsonString()).RootElement,
            };
            return element.ValueKind == JsonValueKind.Object
                ? (element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()), null)
                : (new Dictionary<string, JsonElement>(), "Los argumentos deben ser un objeto JSON.");
        }
        catch (JsonException)
        {
            return (new Dictionary<string, JsonElement>(), "Los argumentos no son JSON válido; vuelve a intentarlo.");
        }
    }

    private static string Trim(string text) => text.Length <= 300 ? text : text[..300];
}
