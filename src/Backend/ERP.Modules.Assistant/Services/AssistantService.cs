using System.Text.Json;
using System.Text.Json.Nodes;
using ERP.BuildingBlocks.Domain;
using ERP.Modules.Inventory.Contracts;
using Microsoft.Extensions.Logging;

namespace ERP.Modules.Assistant.Services;

public sealed record ChatTurn(string Role, string Text);

public sealed record ChatRequest(IReadOnlyList<ChatTurn> Messages);

public sealed record ChatResponse(string Reply, IReadOnlyList<PromotionPreview> Proposals, IReadOnlyList<string> ToolsUsed);

public sealed record AssistantStatus(bool Enabled, string Model, string Message);

/// <summary>
/// Conversación con Orvi. Bucle de herramientas propio porque las herramientas tienen que
/// correr dentro de la API, con la empresa y los permisos del usuario, y porque ninguna acción se ejecuta sin que el
/// usuario la confirme en la pantalla.
/// </summary>
public sealed class AssistantService(
    ChatModelClient model,
    AssistantOptions options,
    AssistantTools tools,
    TimeProvider clock,
    ILogger<AssistantService> logger)
{
    public const int MaxTurns = 30;
    public const int MaxMessageLength = 2000;
    private static readonly TimeZoneInfo EcuadorTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");

    public AssistantStatus Status() => options.Enabled
        ? new AssistantStatus(true, options.Model, "Orvi está listo.")
        : new AssistantStatus(false, options.Model,
            "Orvi no está configurado en este servidor. Cree una clave gratuita en console.groq.com y guárdela con "
            + "`dotnet user-secrets set Assistant:ApiKey <clave>` o en la variable GROQ_API_KEY; luego reinicie la API. "
            + "El panel anti-pérdidas funciona igual sin el bot.");

    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct)
    {
        if (!options.Enabled)
        {
            throw new DomainException("assistant_not_configured", Status().Message);
        }

        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = SystemPrompt() } };
        foreach (var turn in Validate(request))
        {
            messages.Add(new JsonObject { ["role"] = turn.Role, ["content"] = turn.Text });
        }

        var toolDefinitions = ToolDefinitions();
        var used = new List<string>();
        for (var round = 0; round < options.MaxToolRounds; round++)
        {
            ModelReply reply;
            try
            {
                reply = await model.CompleteAsync(messages, toolDefinitions, ct);
            }
            catch (ChatModelException ex)
            {
                logger.LogWarning(ex, "Orvi no pudo responder: el servicio de IA devolvió un error.");
                throw new DomainException("assistant_unavailable", ex.Status == 429
                    ? "Orvi alcanzó el límite gratuito de consultas por minuto. Espere un momento y vuelva a preguntar."
                    : "Orvi no pudo responder en este momento. Revise la conexión a internet y la clave del servicio de IA.");
            }

            if (reply.ToolCalls.Count == 0)
            {
                var text = reply.Text?.Trim() ?? string.Empty;
                if (reply.FinishReason == "length")
                {
                    text += "\n\n(La respuesta quedó incompleta; pide un resumen más corto.)";
                }

                return new ChatResponse(text, tools.Proposals, used);
            }

            messages.Add(reply.AssistantMessage);
            foreach (var call in reply.ToolCalls)
            {
                used.Add(call.Name);
                var outcome = call.ArgumentsError is { } problem
                    ? AssistantTools.ToolOutcome.Fail(problem)
                    : await tools.RunAsync(call.Name, call.Arguments, ct);
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = call.Id,
                    ["name"] = call.Name,
                    ["content"] = outcome.IsError ? "ERROR: " + outcome.Content : outcome.Content,
                });
            }
        }

        return new ChatResponse("Necesité demasiados pasos para responder. Hazme una pregunta más concreta, por ejemplo sobre un producto.",
            tools.Proposals, used);
    }

    private static List<ChatTurn> Validate(ChatRequest request)
    {
        var turns = (request.Messages ?? [])
            .Where(t => t is not null && !string.IsNullOrWhiteSpace(t.Text))
            .Select(t => new ChatTurn(t.Role == "assistant" ? "assistant" : "user", t.Text.Trim()))
            .TakeLast(MaxTurns)
            .SkipWhile(t => t.Role != "user")
            .ToList();

        if (turns.Count == 0 || turns[^1].Role != "user")
        {
            throw new DomainException("assistant_message_required", "Escriba una pregunta para Orvi.");
        }

        if (turns.Any(t => t.Text.Length > MaxMessageLength))
        {
            throw new DomainException("assistant_message_too_long", $"Cada mensaje admite hasta {MaxMessageLength} caracteres.");
        }

        return turns;
    }

    private string SystemPrompt()
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), EcuadorTimeZone).DateTime);
        return $"""
            Eres Orvi, el asistente anti-pérdidas de Orvix, un ERP para comercios de Ecuador. Hablas con el dueño o el
            encargado de un negocio (por ejemplo, una agroveterinaria de Santo Domingo). Tu trabajo es que no pierda dinero
            por productos que vencen, mercadería que no se mueve o fechas de venta que se le pasan.

            Hoy es {today:yyyy-MM-dd} (hora de Ecuador). Los montos están en dólares (USD).

            Cómo trabajas:
            - Cada número que digas sale de una herramienta. Si no lo consultaste, no lo afirmes.
            - Antes de hablar de un producto que el usuario nombra, búscalo con buscar_producto y usa su id.
            - Explica el riesgo en dinero: cuánto puede perder y cuánto recupera con la acción que propones.
            - Nunca propongas vender bajo el costo; el sistema lo rechaza. Si el margen no alcanza, sugiere combos,
              trasladar a otra bodega o negociar con el proveedor.
            - Para crear una oferta usa proponer_oferta. Eso solo la muestra con un botón Confirmar: di que el usuario
              debe confirmarla y nunca digas que ya está creada.
            - Si una herramienta devuelve un error, explícalo con palabras simples.

            Cómo escribes: en español, tuteando, breve y directo, como un buen asesor comercial. El chat es angosto:
            - Empieza con una frase que resuma lo más importante (por ejemplo, cuánto dinero está en riesgo).
            - Luego una lista con guiones, un producto por línea: nombre en **negrita**, el problema y la acción en una sola frase.
            - Máximo 5 productos; si hay más, di cuántos faltan.
            - Termina con una sola pregunta corta sobre qué oferta preparar.
            - Usa **negrita** solo para nombres de productos y montos clave. Sin tablas, sin títulos con #, sin emojis.
            Fechas como 31/12/2026 y montos como USD 12,50.
            """;
    }

    /// <summary>Herramientas en el formato de funciones compatible con OpenAI.</summary>
    private static JsonArray ToolDefinitions() => [.. AssistantTools.Definitions
        .Select(d => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = d.Name,
                ["description"] = d.Description,
                ["parameters"] = JsonSerializer.SerializeToNode(d.Schema),
            },
        })];
}
