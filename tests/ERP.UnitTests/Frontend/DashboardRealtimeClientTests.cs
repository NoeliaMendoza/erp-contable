using System.Threading.Channels;
using ERP.Frontend;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.UnitTests.Frontend;

/// <summary>El cliente en tiempo real contra un concentrador SignalR local que imita al de la API.</summary>
public sealed class DashboardRealtimeClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed class TestDashboardHub : Hub
    {
        public static Guid Forbidden { get; set; }

        public async Task Subscribe(Guid tenantId)
        {
            if (tenantId == Forbidden)
            {
                throw new HubException("Sin acceso a la empresa.");
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, tenantId.ToString("D"));
        }
    }

    private sealed class Tokens : IAccessTokenProvider
    {
        public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>("token");
        public void ReportUnauthorized(string rejectedAccessToken)
        {
        }
    }

    private static async Task<WebApplication> StartHubAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSignalR();
        var app = builder.Build();
        app.UseWebSockets();
        app.MapHub<TestDashboardHub>("/hubs/dashboard");
        await app.StartAsync(Ct);
        return app;
    }

    private static Uri Address(WebApplication app) =>
        new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First() + "/");

    private static async Task EndedAsync(Task watch)
    {
        try
        {
            await watch;
        }
        catch (OperationCanceledException)
        {
            // La espera entre reintentos termina al cancelar.
        }
    }

    [Fact]
    public async Task Recibe_solo_los_cambios_de_su_empresa_y_avisa_la_conexion()
    {
        await using var app = await StartHubAsync();
        var tenant = Guid.NewGuid();
        var changes = Channel.CreateUnbounded<string>();
        var states = Channel.CreateUnbounded<bool>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var client = new DashboardRealtimeClient(new FrontendSettings(Address(app)), new Tokens());

        var watch = client.WatchAsync(tenant, area => changes.Writer.TryWrite(area), online => states.Writer.TryWrite(online), stop.Token);
        Assert.True(await states.Reader.ReadAsync(Ct));

        var hub = app.Services.GetRequiredService<IHubContext<TestDashboardHub>>();
        await hub.Clients.Group(Guid.NewGuid().ToString("D")).SendAsync("DashboardChanged", Guid.NewGuid(), "inventory", Ct);
        await hub.Clients.All.SendAsync("DashboardChanged", Guid.NewGuid(), "platform", Ct);
        await hub.Clients.Group(tenant.ToString("D")).SendAsync("DashboardChanged", tenant, "sales", Ct);
        Assert.Equal("sales", await changes.Reader.ReadAsync(Ct));

        await stop.CancelAsync();
        await EndedAsync(watch);
        Assert.False(await states.Reader.ReadAsync(Ct));
        Assert.False(changes.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Si_la_suscripcion_falla_o_el_servidor_cae_reintenta_hasta_cancelar()
    {
        var app = await StartHubAsync();
        var tenant = Guid.NewGuid();
        TestDashboardHub.Forbidden = tenant;
        var states = Channel.CreateUnbounded<bool>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var client = new DashboardRealtimeClient(new FrontendSettings(Address(app)), new Tokens());

        var watch = client.WatchAsync(tenant, _ => { }, online => states.Writer.TryWrite(online), stop.Token);
        Assert.False(await states.Reader.ReadAsync(Ct));

        TestDashboardHub.Forbidden = Guid.Empty;
        var other = Guid.NewGuid();
        using var second = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var secondStates = Channel.CreateUnbounded<bool>();
        var secondWatch = client.WatchAsync(other, _ => { }, online => secondStates.Writer.TryWrite(online), second.Token);
        Assert.True(await secondStates.Reader.ReadAsync(Ct));
        await app.StopAsync(Ct);
        await app.DisposeAsync();
        Assert.False(await secondStates.Reader.ReadAsync(Ct));

        await stop.CancelAsync();
        await second.CancelAsync();
        await EndedAsync(watch);
        await EndedAsync(secondWatch);
    }
}
