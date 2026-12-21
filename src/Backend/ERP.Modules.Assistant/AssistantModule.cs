using ERP.BuildingBlocks.Security;
using ERP.Modules.Assistant.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.Modules.Assistant;

/// <summary>
/// Módulo Asistente: Orvi, el bot anti-pérdidas. Conversa con un modelo de lenguaje gratuito (Groq por defecto) mediante
/// el formato de chat compatible con OpenAI, y consulta los datos solo a través de <c>ILossPreventionAdvisor</c>
/// (contrato de Inventario). Nunca guarda nada por su cuenta: propone ofertas y el usuario las confirma en pantalla.
/// </summary>
public static class AssistantModule
{
    public const string Module = "assistant";

    public static readonly ModuleDescriptor Descriptor = new(Module, "Asistente", "Mendoza");

    public static IServiceCollection AddAssistantModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddControllers().AddApplicationPart(typeof(AssistantModule).Assembly);
        var options = AssistantOptions.From(configuration);
        services.AddSingleton(options);
        services.AddHttpClient<ChatModelClient>(http =>
        {
            http.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
            http.Timeout = TimeSpan.FromSeconds(60);
        });
        services.AddScoped<AssistantTools>();
        services.AddScoped<AssistantService>();
        services.AddSingleton<IPermissionProvider, AssistantPermissionProvider>();
        return services;
    }
}

/// <summary>
/// Configuración del bot (sección <c>Assistant</c>). Ningún valor secreto vive en el repositorio: la clave se pone en
/// User Secrets (<c>Assistant:ApiKey</c>) o en la variable de entorno <c>GROQ_API_KEY</c>.
/// </summary>
public sealed record AssistantOptions(bool Enabled, string BaseUrl, string Model, string? ApiKey, int MaxToolRounds)
{
    /// <summary>Groq: gratuito, sin tarjeta, compatible con OpenAI y con uso de herramientas.</summary>
    public const string DefaultBaseUrl = "https://api.groq.com/openai/v1";

    public const string DefaultModel = "llama-3.3-70b-versatile";

    public static AssistantOptions From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Assistant");
        var baseUrl = string.IsNullOrWhiteSpace(section["BaseUrl"]) ? DefaultBaseUrl : section["BaseUrl"]!.Trim();
        var apiKey = new[] { section["ApiKey"], Environment.GetEnvironmentVariable("GROQ_API_KEY") }
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

        // Un servidor local (por ejemplo Ollama) no pide clave; cualquier servicio en internet sí.
        var isLocal = Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback;
        var enabled = (apiKey is not null || isLocal)
            && !string.Equals(section["Enabled"], "false", StringComparison.OrdinalIgnoreCase);
        var model = string.IsNullOrWhiteSpace(section["Model"]) ? DefaultModel : section["Model"]!.Trim();
        var rounds = int.TryParse(section["MaxToolRounds"], out var r) && r is > 0 and <= 20 ? r : 8;
        return new AssistantOptions(enabled, baseUrl, model, apiKey, rounds);
    }
}

public static class AssistantPermissions
{
    /// <summary>Conversar con Orvi. Los datos que ve dependen además de los permisos de Inventario del usuario.</summary>
    public const string Use = "assistant.use";
}

public sealed class AssistantPermissionProvider : IPermissionProvider
{
    public IEnumerable<PermissionDefinition> GetPermissions() =>
    [
        new(AssistantPermissions.Use, AssistantModule.Module, "Conversar con Orvi, el asistente anti-pérdidas"),
    ];
}
