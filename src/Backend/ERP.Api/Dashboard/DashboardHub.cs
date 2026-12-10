using ERP.BuildingBlocks.Tenancy;
using ERP.Infrastructure.Persistence;
using ERP.Infrastructure.Web;
using Microsoft.AspNetCore.SignalR;

namespace ERP.Api.Dashboard;

[RequireTenant]
public sealed class DashboardHub : Hub
{
    private static readonly Dictionary<string, string[]> ReadPermissions = new()
    {
        ["sales"] = ["sales.invoices.read"],
        ["inventory"] = ["inventory.kardex.read", "inventory.products.read", "inventory.pricelists.read"],
        ["purchases"] = ["purchases.documents.read"],
        ["platform"] = ["platform.branches.read", "platform.taxpayers.read"],
    };

    public override Task OnConnectedAsync()
    {
        if (Tenant?.TenantId is null)
        {
            Context.Abort();
        }

        return base.OnConnectedAsync();
    }

    public async Task Subscribe(Guid tenantId)
    {
        var tenant = Tenant;
        if (tenant is null || tenant.TenantId != tenantId || tenant.UserId is not { } userId)
        {
            throw new HubException("Empresa no autorizada.");
        }

        var resolver = Context.GetHttpContext()!.RequestServices.GetRequiredService<ITenantAccessResolver>();
        var access = await resolver.ResolveAsync(userId, tenantId, Context.ConnectionAborted);
        if (!access.Granted)
        {
            Context.Abort();
            return;
        }

        foreach (var (area, permissions) in ReadPermissions)
        {
            var group = Group(tenantId, area);
            if (permissions.Any(access.Permissions.Contains))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, group, Context.ConnectionAborted);
            }
            else
            {
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, group, Context.ConnectionAborted);
            }
        }
    }

    private ITenantContext? Tenant => Context.GetHttpContext()?.RequestServices.GetRequiredService<ITenantContext>();

    internal static string Group(Guid tenantId, string area) => $"{tenantId:D}:{area}";
    internal static bool Supports(string area) => ReadPermissions.ContainsKey(area);
}

internal sealed class DashboardCommitSink(IHubContext<DashboardHub> hub, ILogger<DashboardCommitSink> logger) : ITenantCommitSink
{
    public async Task PublishAsync(Guid tenantId, IReadOnlyCollection<string> areas)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await Task.WhenAll(areas.Where(DashboardHub.Supports).Select(area =>
                hub.Clients.Group(DashboardHub.Group(tenantId, area))
                    .SendAsync("DashboardChanged", tenantId, area, timeout.Token)));
        }
        catch (Exception ex)
        {
            // La transacción ya se confirmó. Un fallo del canal no puede convertirla en un error para el operador.
            logger.LogWarning(ex, "No se pudo enviar la actualización del dashboard para {TenantId}.", tenantId);
        }
    }
}
