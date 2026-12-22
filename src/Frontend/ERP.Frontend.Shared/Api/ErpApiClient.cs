using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Shared.Api;

/// <summary>Error de la API traducido a un mensaje comprensible en español.</summary>
public sealed class ApiException(HttpStatusCode status, string message, ProblemDetailsModel? problem)
    : Exception(message)
{
    public HttpStatusCode Status { get; } = status;

    public ProblemDetailsModel? Problem { get; } = problem;
}

/// <summary>Cliente HTTP tipado para /api/v1. Centraliza cabeceras de sesión y manejo de ProblemDetails.</summary>
public sealed class ErpApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private Guid? _pinnedTenant;

    public ErpApiClient ForTenant(Guid tenantId) => new(http) { _pinnedTenant = tenantId };

    /// <summary>Alta pública de un emprendedor: crea su cuenta y su empresa. No necesita sesión iniciada.</summary>
    public Task<RegisteredAccount> RegisterAccountAsync(RegisterAccount request, CancellationToken ct = default) =>
        SendJsonAsync<RegisteredAccount>(HttpMethod.Post, "account/register", request, ct);

    public Task<MyProfile> GetMyProfileAsync(CancellationToken ct = default) => GetAsync<MyProfile>("api/v1/me", ct);

    public Task<CurrentTenant> GetCurrentTenantAsync(CancellationToken ct = default) => GetAsync<CurrentTenant>("api/v1/tenant/current", ct);

    public Task<IReadOnlyList<Branch>> GetBranchesAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<Branch>>("api/v1/tenant/branches", ct);

    public Task<IReadOnlyList<Taxpayer>> GetTaxpayersAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<Taxpayer>>("api/v1/tenant/taxpayers", ct);

    public Task<CurrentTenant> UpdateTenantSettingsAsync(UpdateTenantSettings request, CancellationToken ct = default) =>
        SendJsonAsync<CurrentTenant>(HttpMethod.Put, "api/v1/tenant/current", request, ct);

    public Task<Taxpayer> UpdateTaxpayerAsync(Guid id, UpdateTaxpayer request, CancellationToken ct = default) =>
        SendJsonAsync<Taxpayer>(HttpMethod.Put, $"api/v1/tenant/taxpayers/{id}", request, ct);

    public Task<Establishment> CreateEstablishmentAsync(CreateEstablishment request, CancellationToken ct = default) =>
        SendJsonAsync<Establishment>(HttpMethod.Post, "api/v1/tenant/taxpayers/establishments", request, ct);

    public Task<Establishment> UpdateEstablishmentAsync(Guid id, UpdateEstablishment request, CancellationToken ct = default) =>
        SendJsonAsync<Establishment>(HttpMethod.Put, $"api/v1/tenant/taxpayers/establishments/{id}", request, ct);

    public Task<EmissionPoint> CreateEmissionPointAsync(CreateEmissionPoint request, CancellationToken ct = default) =>
        SendJsonAsync<EmissionPoint>(HttpMethod.Post, "api/v1/tenant/taxpayers/emission-points", request, ct);

    public Task<EmissionPoint> UpdateEmissionPointAsync(Guid id, UpdateEmissionPoint request, CancellationToken ct = default) =>
        SendJsonAsync<EmissionPoint>(HttpMethod.Put, $"api/v1/tenant/taxpayers/emission-points/{id}", request, ct);

    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(DateTimeOffset? fromUtc, DateTimeOffset? toUtc,
        Guid? actorUserId, string? action, CancellationToken ct = default)
    {
        var query = new List<string>();
        if (fromUtc is { } from) query.Add($"fromUtc={Uri.EscapeDataString(from.ToString("O"))}");
        if (toUtc is { } to) query.Add($"toUtc={Uri.EscapeDataString(to.ToString("O"))}");
        if (actorUserId is { } actor) query.Add($"actorUserId={actor:D}");
        if (!string.IsNullOrWhiteSpace(action)) query.Add($"action={Uri.EscapeDataString(action.Trim())}");
        var suffix = query.Count == 0 ? string.Empty : "?" + string.Join("&", query);
        return GetAsync<IReadOnlyList<AuditEntry>>($"api/v1/tenant/audit{suffix}", ct);
    }

    public Task<IReadOnlyList<TenantUser>> GetTenantUsersAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<TenantUser>>("api/v1/tenant/users", ct);

    public Task<IReadOnlyList<PlatformRole>> GetPlatformRolesAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<PlatformRole>>("api/v1/tenant/roles", ct);

    public Task<IReadOnlyList<PlatformPermission>> GetPlatformPermissionsAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<PlatformPermission>>("api/v1/tenant/roles/permissions", ct);

    public Task<TenantUser> InviteTenantUserAsync(InviteTenantUser request, CancellationToken ct = default) => SendJsonAsync<TenantUser>(HttpMethod.Post, "api/v1/tenant/users", request, ct);

    public async Task SetMembershipStatusAsync(Guid id, bool active, CancellationToken ct = default) =>
        await SendJsonAsync<object>(HttpMethod.Patch, $"api/v1/tenant/users/{id}/status", new SetMembershipStatus(active), ct);

    public Task<PlatformRole> SavePlatformRoleAsync(PlatformRole? existing, SavePlatformRole request, CancellationToken ct = default) =>
        SendJsonAsync<PlatformRole>(existing is null ? HttpMethod.Post : HttpMethod.Put,
            existing is null ? "api/v1/tenant/roles" : $"api/v1/tenant/roles/{existing.Id}", request, ct);

    public async Task AssignUserRolesAsync(Guid membershipId, IReadOnlyList<Guid> roleIds, CancellationToken ct = default) =>
        await SendJsonAsync<object>(HttpMethod.Put, $"api/v1/tenant/users/{membershipId}/roles", new { roleIds }, ct);

    public async Task<Branch> CreateBranchAsync(CreateBranch request, CancellationToken ct = default)
    {
        using var response = await SendAsync(() => http.PostAsJsonAsync("api/v1/tenant/branches", request, Json, ct));
        return await ReadAsync<Branch>(response, ct);
    }

    public Task<Branch> SetBranchStatusAsync(Guid id, bool active, CancellationToken ct = default) =>
        SendJsonAsync<Branch>(HttpMethod.Patch, $"api/v1/tenant/branches/{id}/status", new { isActive = active }, ct);

    /// <summary>
    /// GET genérico. Punto de extensión para los clientes de cada módulo (p. ej. <c>InventoryApi</c>):
    /// reutilizan cabeceras de sesión y traducción de errores sin editar esta clase.
    /// </summary>
    public async Task<T> GetAsync<T>(string url, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (_pinnedTenant is { } tenantId)
        {
            request.Options.Set(SessionHeadersHandler.PinnedTenant, tenantId);
        }
        using var response = await SendAsync(() => http.SendAsync(request, ct));
        return await ReadAsync<T>(response, ct);
    }

    /// <summary>POST/PUT/PATCH genérico con cuerpo JSON (camelCase). Ver <see cref="GetAsync{T}"/>.</summary>
    public async Task<T> SendJsonAsync<T>(HttpMethod method, string url, object body, CancellationToken ct = default)
    {
        using var response = await SendAsync(() =>
        {
            var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body, body.GetType(), options: Json) };
            return http.SendAsync(request, ct);
        });
        return await ReadAsync<T>(response, ct);
    }

    public async Task<byte[]> PostForBytesAsync(string url, object body, CancellationToken ct = default)
    {
        using var response = await SendAsync(() => http.PostAsJsonAsync(url, body, Json, ct));
        if (!response.IsSuccessStatusCode)
            throw await ToExceptionAsync(response, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            return await send();
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException(HttpStatusCode.ServiceUnavailable,
                "No se pudo conectar con el servidor del ERP. Verifique que la API esté en ejecución y la dirección configurada.", null)
            { HelpLink = ex.Message };
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return (await response.Content.ReadFromJsonAsync<T>(Json, ct))!;
        }

        throw await ToExceptionAsync(response, ct);
    }

    /// <summary>Títulos genéricos en inglés que ASP.NET Core agrega solo; no se muestran al usuario.</summary>
    private static readonly HashSet<string> DefaultEnglishTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bad Request", "Unauthorized", "Forbidden", "Not Found", "Method Not Allowed", "Not Acceptable",
        "Request Timeout", "Conflict", "Gone", "Precondition Failed", "Unsupported Media Type",
        "Unprocessable Entity", "Too Many Requests", "Internal Server Error", "Service Unavailable",
        "An error occurred while processing your request.", "One or more validation errors occurred.",
    };

    internal static async Task<ApiException> ToExceptionAsync(HttpResponseMessage response, CancellationToken ct)
    {
        ProblemDetailsModel? problem = null;
        try
        {
            problem = await response.Content.ReadFromJsonAsync<ProblemDetailsModel>(Json, ct);
        }
        catch (JsonException)
        {
            // Respuesta sin cuerpo ProblemDetails: se usa el mensaje genérico.
        }
        catch (NotSupportedException)
        {
        }

        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Sesión no válida. Vuelva a iniciar sesión.",
            HttpStatusCode.Forbidden => problem?.Detail ?? "No tiene permiso para esta operación en la empresa seleccionada.",
            HttpStatusCode.NotFound => problem?.Detail ?? "El recurso no existe o no pertenece a la empresa activa.",
            HttpStatusCode.BadRequest when problem?.Errors is { Count: > 0 } errors =>
                string.Join(Environment.NewLine, errors.SelectMany(e => e.Value)),
            _ when problem?.Detail is { Length: > 0 } detail => detail,
            _ when problem?.Title is { Length: > 0 } title && !DefaultEnglishTitles.Contains(title) => title,
            // Sin detalle del servidor, un mensaje entendible y sin códigos HTTP.
            _ when (int)response.StatusCode >= 500 =>
                "El servidor no pudo completar la operación. Intente de nuevo en unos minutos; si continúa, avise al administrador.",
            _ => "No se pudo completar la operación. Revise los datos e intente de nuevo.",
        };

        return new ApiException(response.StatusCode, message, problem);
    }
}

/// <summary>
/// Agrega a cada solicitud el token de acceso (<c>Authorization: Bearer</c>) y la empresa seleccionada (<c>X-Tenant-Id</c>).
/// Si la API responde 401, avisa una sola vez al proveedor de tokens (fin de sesión) y NO reintenta.
/// Sin <paramref name="tokens"/> (solo pruebas unitarias) no se adjunta token.
/// </summary>
public sealed class SessionHeadersHandler(SessionState session, IAccessTokenProvider? tokens = null) : DelegatingHandler
{
    public const string TenantHeader = "X-Tenant-Id";
    internal static readonly HttpRequestOptionsKey<Guid> PinnedTenant = new("ErpTenant");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var accessToken = tokens is null ? null : await tokens.GetAccessTokenAsync(cancellationToken);
        request.Headers.Authorization = accessToken is null ? null : new AuthenticationHeaderValue("Bearer", accessToken);

        request.Headers.Remove(TenantHeader);
        var selectedTenant = request.Options.TryGetValue(PinnedTenant, out var pinned) ? pinned : session.TenantId;
        if (selectedTenant is { } tenantId)
        {
            request.Headers.Add(TenantHeader, tenantId.ToString());
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized && accessToken is not null)
        {
            tokens!.ReportUnauthorized(accessToken);
        }

        return response;
    }
}
