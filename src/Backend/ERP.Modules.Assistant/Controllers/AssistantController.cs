using ERP.Infrastructure.Web;
using ERP.Modules.Assistant.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ERP.Modules.Assistant.Controllers;

/// <summary>Chat con Orvi, el asistente anti-pérdidas.</summary>
[Route(ApiRoutes.V1 + "/assistant")]
[Tags("Assistant")]
public sealed class AssistantController(AssistantService service) : ApiControllerBase
{
    [HttpGet("status")]
    [RequirePermission(AssistantPermissions.Use)]
    public AssistantStatus Status() => service.Status();

    [HttpPost("chat")]
    [RequirePermission(AssistantPermissions.Use)]
    public Task<ChatResponse> Chat(ChatRequest request, CancellationToken ct) => service.ChatAsync(request, ct);
}
