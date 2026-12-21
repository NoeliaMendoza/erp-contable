using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using ERP.BuildingBlocks.Domain;
using ERP.BuildingBlocks.Tenancy;
using ERP.Modules.Inventory.Contracts;

namespace ERP.Modules.Assistant.Services;

/// <summary>
/// Herramientas que Orvi puede usar. Todas leen a través de <see cref="ILossPreventionAdvisor"/>, así que respetan
/// la empresa activa (RLS) y los permisos del usuario que pregunta. Ninguna modifica datos.
/// </summary>
public sealed class AssistantTools(ILossPreventionAdvisor advisor, ITenantContext tenant)
{
    public const string LossesRead = "inventory.losses.read";
    public const string PromotionsManage = "inventory.promotions.manage";

    // El JSON solo viaja al modelo de IA (nunca a HTML): sin escapar tildes, que gastan tokens y se leen peor.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Ofertas propuestas durante la respuesta actual; la pantalla las muestra con un botón Confirmar.</summary>
    public List<PromotionPreview> Proposals { get; } = [];

    public static IReadOnlyList<ToolDefinition> Definitions { get; } =
    [
        new("ver_riesgos_de_perdida",
            "Panel anti-pérdidas de la empresa: lotes por vencer con la cantidad que no alcanzará a venderse al ritmo actual, "
            + "su valor en riesgo y el descuento recomendado; mercadería quieta; fechas comerciales próximas. "
            + "Úsala para preguntas generales como '¿qué me puede hacer perder plata?'.",
            new { type = "object", properties = new { }, additionalProperties = false }, []),
        new("buscar_producto",
            "Busca artículos por nombre o código (SKU). Devuelve hasta 10 coincidencias con su id. "
            + "Úsala antes de consultar o proponer algo sobre un producto que el usuario nombró.",
            new
            {
                type = "object",
                properties = new { texto = new { type = "string", description = "Parte del nombre o del código" } },
                required = new[] { "texto" },
                additionalProperties = false,
            }, ["texto"]),
        new("ver_ventas_producto",
            "Ritmo de ventas de un artículo (últimos 30 y 60 días), existencia, días que dura el stock, costo promedio, "
            + "precio, descuento máximo sin pérdida, lotes con vencimiento y ofertas activas.",
            new
            {
                type = "object",
                properties = new { producto_id = new { type = "string", description = "Id del artículo (de buscar_producto)" } },
                required = new[] { "producto_id" },
                additionalProperties = false,
            }, ["producto_id"]),
        new("ver_ofertas_activas",
            "Ofertas anti-pérdidas vigentes o programadas de la empresa.",
            new { type = "object", properties = new { }, additionalProperties = false }, []),
        new("proponer_oferta",
            "Prepara una oferta temporal de un artículo y la muestra al usuario con un botón Confirmar. NO la crea: "
            + "solo existe cuando el usuario la confirma. El sistema rechaza descuentos que dejen el precio bajo el costo.",
            new
            {
                type = "object",
                properties = new
                {
                    producto_id = new { type = "string", description = "Id del artículo" },
                    descuento_porcentaje = new { type = "number", description = "Descuento entre 1 y 90" },
                    hasta = new { type = "string", description = "Último día de la oferta, formato AAAA-MM-DD" },
                    desde = new { type = "string", description = "Primer día (AAAA-MM-DD); omítalo para empezar hoy" },
                    motivo = new { type = "string", description = "Por qué conviene, en una frase para el dueño" },
                    lote_id = new { type = "string", description = "Id del lote que motiva la oferta, si aplica" },
                },
                required = new[] { "producto_id", "descuento_porcentaje", "hasta", "motivo" },
                additionalProperties = false,
            }, ["producto_id", "descuento_porcentaje", "hasta", "motivo"]),
    ];

    /// <summary>Ejecuta una herramienta y devuelve el resultado en JSON, o un error legible que el modelo puede explicar.</summary>
    public async Task<ToolOutcome> RunAsync(string name, IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct)
    {
        try
        {
            if (!tenant.HasPermission(LossesRead))
            {
                return ToolOutcome.Fail("El usuario no tiene permiso para consultar el asistente anti-pérdidas.");
            }

            return name switch
            {
                "ver_riesgos_de_perdida" => ToolOutcome.Ok(Compact(await advisor.GetReportAsync(ct))),
                "buscar_producto" => ToolOutcome.Ok(await advisor.FindProductsAsync(Text(input, "texto") ?? string.Empty, ct)),
                "ver_ventas_producto" => ToolOutcome.Ok(await advisor.GetProductSalesAsync(Id(input, "producto_id"), ct)),
                "ver_ofertas_activas" => ToolOutcome.Ok(await advisor.ListPromotionsAsync(true, ct)),
                "proponer_oferta" => await ProposeAsync(input, ct),
                _ => ToolOutcome.Fail($"Herramienta desconocida: {name}."),
            };
        }
        catch (ToolInputException ex)
        {
            return ToolOutcome.Fail(ex.Message);
        }
        catch (NotFoundException)
        {
            return ToolOutcome.Fail("No existe ese registro en la empresa activa. Busque el artículo de nuevo.");
        }
        catch (DomainException ex)
        {
            return ToolOutcome.Fail(ex.Message);
        }
    }

    private async Task<ToolOutcome> ProposeAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken ct)
    {
        if (!tenant.HasPermission(PromotionsManage))
        {
            return ToolOutcome.Fail("El usuario no tiene permiso para crear ofertas. Explíquele qué haría y que lo pida a quien administra.");
        }

        var discount = input.TryGetValue("descuento_porcentaje", out var d) && d.ValueKind == JsonValueKind.Number
            ? decimal.Round(d.GetDecimal(), 2)
            : throw new ToolInputException("Falta descuento_porcentaje.");
        var request = new CreatePromotionRequest(
            Id(input, "producto_id"),
            discount,
            Date(input, "hasta") ?? throw new ToolInputException("Falta la fecha 'hasta' (AAAA-MM-DD)."),
            Date(input, "desde"),
            null,
            Text(input, "motivo"),
            Text(input, "lote_id") is { Length: > 0 } lot ? ParseId(lot, "lote_id") : null);
        var preview = await advisor.PreviewPromotionAsync(request, ct);
        if (!preview.IsValid)
        {
            return ToolOutcome.Fail($"La oferta no es válida: {preview.Problem}");
        }

        Proposals.Add(preview);
        return ToolOutcome.Ok(new
        {
            estado = "Propuesta mostrada al usuario con un botón Confirmar. Aún NO está creada.",
            propuesta = preview,
        });
    }

    /// <summary>Recorta el informe para que la respuesta del modelo se apoye en lo importante.</summary>
    private static object Compact(LossPreventionReport report) => new
    {
        resumen = report.Summary,
        lotes_por_vencer = report.ExpiringLots.Take(12),
        mercaderia_quieta = report.IdleStock.Take(8),
        fechas_comerciales = report.CommercialDates.Take(4),
    };

    private static string? Text(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        input.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;

    private static Guid Id(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        ParseId(Text(input, key) ?? throw new ToolInputException($"Falta {key}."), key);

    private static Guid ParseId(string value, string key) =>
        Guid.TryParse(value, out var id) ? id : throw new ToolInputException($"{key} no es un id válido; use buscar_producto.");

    private static DateOnly? Date(IReadOnlyDictionary<string, JsonElement> input, string key) =>
        Text(input, key) is { Length: > 0 } value
            ? DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : throw new ToolInputException($"{key} debe tener el formato AAAA-MM-DD.")
            : null;

    public sealed record ToolDefinition(string Name, string Description, object Schema, string[] Required);

    public sealed record ToolOutcome(string Content, bool IsError)
    {
        public static ToolOutcome Ok(object value) => new(JsonSerializer.Serialize(value, Json), false);

        public static ToolOutcome Fail(string message) => new(message, true);
    }

    private sealed class ToolInputException(string message) : Exception(message);
}
