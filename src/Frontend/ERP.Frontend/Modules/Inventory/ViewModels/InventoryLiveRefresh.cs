using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Shared.Api;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

/// <summary>
/// Recarga una pantalla cuando el servidor avisa por WebSocket que cambió su área (inventario, empresa…).
/// Reemplaza al botón «Actualizar».
/// </summary>
public sealed partial class InventoryLiveRefresh(IDashboardRealtime? client = null, Guid? tenantId = null, params string[] areas)
    : ObservableObject, IDisposable
{
    private readonly string[] _areas = areas.Length > 0 ? areas : ["inventory"];

    private CancellationTokenSource? _run;

    [ObservableProperty]
    public partial string? ConnectionWarning { get; private set; }

    internal static void Bind<T>(
        UserControl view, Func<T, InventoryLiveRefresh> live, Func<T, bool> busy,
        Func<T, CancellationToken, Task> refresh)
    {
        InventoryLiveRefresh? active = null;
        view.Loaded += (_, _) => Start();
        view.Unloaded += (_, _) => Stop();
        view.DataContextChanged += (_, _) =>
        {
            if (view.IsLoaded)
                Start();
        };

        void Start()
        {
            Stop();
            if (view.DataContext is T model)
            {
                active = live(model);
                active.Start(() => busy(model), ct => refresh(model, ct));
            }
        }

        void Stop()
        {
            active?.Stop();
            active = null;
        }
    }

    private void Start(Func<bool> busy, Func<CancellationToken, Task> refresh)
    {
        Stop();
        if (client is null || tenantId is not { } company)
            return;

        ConnectionWarning = null;
        _run = new CancellationTokenSource();
        _ = ObserveAsync(client, company, _run, busy, refresh);
    }

    private void Stop()
    {
        var run = _run;
        _run = null;
        run?.Cancel();
    }

    public void Dispose() => Stop();

    private async Task ObserveAsync(IDashboardRealtime realtime, Guid company,
        CancellationTokenSource run, Func<bool> busy, Func<CancellationToken, Task> refresh)
    {
        var ct = run.Token;
        var pending = Channel.CreateBounded<bool>(1);
        var connected = false;
        var watch = realtime.WatchAsync(company, area =>
        {
            if (_areas.Contains(area))
                pending.Writer.TryWrite(true);
        }, online => Dispatcher.UIThread.Post(() =>
        {
            if (_run != run)
                return;

            connected = online;
            if (!online)
                ConnectionWarning = "Reconectando…";
            if (online)
                pending.Writer.TryWrite(true);
        }), ct);

        try
        {
            while (await pending.Reader.WaitToReadAsync(ct))
            {
                await Task.Delay(250, ct);
                while (busy())
                    await Task.Delay(100, ct);
                pending.Reader.TryRead(out _);
                try
                {
                    await refresh(ct);
                    if (_run == run && connected)
                        ConnectionWarning = null;
                }
                catch (ApiException) when (!ct.IsCancellationRequested)
                {
                    if (_run == run && connected)
                        ConnectionWarning = "Sincronización pendiente";
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    pending.Writer.TryWrite(true);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            await run.CancelAsync();
            try
            {
                await watch;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            finally
            {
                if (_run == run)
                {
                    _run = null;
                    ConnectionWarning = null;
                }
                run.Dispose();
            }
        }
    }
}
