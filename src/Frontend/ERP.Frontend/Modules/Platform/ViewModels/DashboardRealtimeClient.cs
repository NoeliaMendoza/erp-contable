using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace ERP.Frontend.Modules.Platform.ViewModels;

/// <summary>Canal en tiempo real que avisa qué área de la empresa cambió después de cada confirmación.</summary>
public interface IDashboardRealtime
{
    Task WatchAsync(Guid tenantId, Action<string> changed, Action<bool> connected, CancellationToken ct);
}

public sealed class DashboardRealtimeClient(FrontendSettings settings, IAccessTokenProvider tokens) : IDashboardRealtime
{
    public async Task WatchAsync(Guid tenantId, Action<string> changed, Action<bool> connected, CancellationToken ct)
    {
        var address = new Uri(settings.ApiBaseUrl, "hubs/dashboard");
        while (!ct.IsCancellationRequested)
        {
            await using var connection = new HubConnectionBuilder()
                .WithUrl(address, options =>
                {
                    options.Transports = HttpTransportType.WebSockets;
                    options.SkipNegotiation = true;
                    options.Headers[SessionHeadersHandler.TenantHeader] = tenantId.ToString("D");
                    options.AccessTokenProvider = () => tokens.GetAccessTokenAsync(ct).AsTask();
                })
                .WithAutomaticReconnect()
                .Build();

            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = connection.On<Guid, string>("DashboardChanged", (eventTenant, area) =>
            {
                if (eventTenant == tenantId && !ct.IsCancellationRequested)
                {
                    changed(area);
                }
            });
            connection.Closed += _ =>
            {
                ended.TrySetResult();
                return Task.CompletedTask;
            };
            connection.Reconnecting += _ =>
            {
                connected(false);
                return Task.CompletedTask;
            };
            connection.Reconnected += async _ =>
            {
                try
                {
                    await SubscribeAsync(connection, tenantId, ct);
                    connected(true);
                }
                catch (Exception ex) when (IsConnectionFailure(ex))
                {
                    ended.TrySetResult();
                }
            };

            try
            {
                await connection.StartAsync(ct);
                await SubscribeAsync(connection, tenantId, ct);
                connected(true);
                await ended.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (IsConnectionFailure(ex))
            {
                // La reconexión de SignalR no cubre el primer intento ni un fallo al suscribirse.
            }
            finally
            {
                connected(false);
            }

            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private static async Task SubscribeAsync(HubConnection connection, Guid tenantId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await connection.InvokeAsync("Subscribe", tenantId, timeout.Token);
    }

    private static bool IsConnectionFailure(Exception error) =>
        error is System.IO.IOException or System.Net.WebSockets.WebSocketException or HttpRequestException
            or TimeoutException or InvalidOperationException or HubException or OperationCanceledException;
}
