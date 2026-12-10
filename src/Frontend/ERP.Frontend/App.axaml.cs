using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ERP.Frontend.Modules.Platform.ViewModels;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shared.Session.Oidc;
using ERP.Frontend.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ERP.Frontend;

public partial class App : Application
{
    private IHost? _host;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        _host = BuildHost();
        _host.Start();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainVm = _host.Services.GetRequiredService<MainWindowViewModel>();
            var mainWindow = new MainWindow { DataContext = mainVm };
            desktop.MainWindow = mainWindow;
            if (Environment.GetEnvironmentVariable("ERP_UI_VERIFY_DIR") is { Length: > 0 } verifyDir)
            {
                mainWindow.Opened += async (_, _) => await RunLiveVerificationAsync(desktop, mainWindow, mainVm, verifyDir);
            }

            desktop.Exit += (_, _) =>
            {
                _host.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                _host.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task RunLiveVerificationAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow window,
        MainWindowViewModel mainVm,
        string outDir)
    {
        try
        {
            Directory.CreateDirectory(outDir);
            var email = Environment.GetEnvironmentVariable("ERP_UI_VERIFY_EMAIL") ?? "ana.admin@demo.local";
            var password = Environment.GetEnvironmentVariable("ERP_UI_VERIFY_PASSWORD") ?? string.Empty;

            window.Width = 1240;
            window.Height = 780;
            await Task.Delay(300);

            var login = (LoginViewModel)mainVm.CurrentPage!;
            login.Email = email;
            login.Password = password;
            await login.SignInCommand.ExecuteAsync(null);
            if (login.ErrorMessage is not null)
            {
                throw new InvalidOperationException($"Login failed: {login.ErrorMessage}");
            }

            if (mainVm.CurrentPage is TenantSelectionViewModel { HasCompanies: true } tenantVm)
            {
                tenantVm.Selected = tenantVm.Memberships.FirstOrDefault(m => m.TenantName.Contains("Andina", StringComparison.OrdinalIgnoreCase))
                    ?? tenantVm.Memberships[0];
                await tenantVm.EnterCommand.ExecuteAsync(null);
            }

            var shell = (ShellViewModel)mainVm.CurrentPage!;
            var dash = shell.Dashboard;

            for (var i = 0; i < 60 && (dash.IsInitialLoading || dash.Sales is null || !dash.IsConnected); i++)
            {
                await Task.Delay(250);
            }

            await Task.Delay(400);
            CaptureWindow(window, Path.Combine(outDir, "01-dashboard-escritorio.png"));

            // Revisar densidad y estados del menú lateral expandido
            foreach (var group in shell.ModuleGroups.Where(g => g.Title is "Ventas" or "Contabilidad"))
            {
                group.IsExpanded = true;
            }

            await Task.Delay(300);
            CaptureWindow(window, Path.Combine(outDir, "01b-menu-expandido.png"));

            foreach (var group in shell.ModuleGroups)
            {
                group.IsExpanded = false;
            }

            await Task.Delay(200);

            // Recorrido 1: Abrir una venta reciente
            if (dash.SalesRows.Count > 0)
            {
                dash.OpenSaleDetailCommand.Execute(dash.SalesRows[0]);
                var detail = (Modules.Sales.ViewModels.SaleDetailViewModel)shell.Content!;
                for (var i = 0; i < 40 && (detail.IsBusy || detail.Sale is null); i++)
                {
                    await Task.Delay(150);
                }

                await Task.Delay(300);
                CaptureWindow(window, Path.Combine(outDir, "02-recorrido-detalle-venta.png"));
                detail.BackCommand.Execute(null);
                await Task.Delay(300);
            }

            // Recorrido 2: Consultar un pendiente («Ver productos bajo mínimo»)
            var stockPending = dash.PendingItems.FirstOrDefault(p => p.Action == "Ver productos bajo mínimo")
                ?? (dash.PendingItems.Count > 0 ? dash.PendingItems[0] : null);
            if (stockPending is not null)
            {
                stockPending.Open.Execute(null);
                if (shell.Content is Modules.Inventory.ViewModels.StockViewModel stockVm)
                {
                    for (var i = 0; i < 40 && (stockVm.IsBusy || stockVm.Items.Count == 0); i++)
                    {
                        await Task.Delay(150);
                    }
                }

                await Task.Delay(350);
                CaptureWindow(window, Path.Combine(outDir, "03-recorrido-pendiente-stock.png"));
                shell.ReturnHomeCommand.Execute(null);
                await Task.Delay(350);
            }

            // Ventana más pequeña (900 x 650)
            window.Width = 900;
            window.Height = 650;
            await Task.Delay(500);
            CaptureWindow(window, Path.Combine(outDir, "04-dashboard-ventana-pequena.png"));

            await File.WriteAllTextAsync(
                Path.Combine(outDir, "verify-summary.txt"),
                $"Connected={dash.IsConnected}; Label={dash.ConnectionLabel}; SalesTotal={dash.SalesTotal}; SalesRows={dash.SalesRows.Count}; Pending={string.Join(", ", dash.PendingItems.Select(p => $"{p.Name}:{p.Count}"))}");
            desktop.Shutdown(0);
        }
        catch (Exception ex)
        {
            await File.WriteAllTextAsync(Path.Combine(outDir, "verify-error.txt"), ex.ToString());
            desktop.Shutdown(1);
        }
    }

    private static void CaptureWindow(MainWindow window, string path)
    {
        window.UpdateLayout();
        var client = window.ClientSize;
        if (client.Width <= 0 || client.Height <= 0)
        {
            return;
        }

        const double scale = 1.5;
        var pixelSize = new PixelSize((int)Math.Round(client.Width * scale), (int)Math.Round(client.Height * scale));
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(pixelSize, new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
#pragma warning disable CS0618
        bitmap.Save(path);
#pragma warning restore CS0618
    }

    private static IHost BuildHost()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        var services = builder.Services;

        // Dirección de la API (también es el emisor OIDC): ERP_API_BASE_URL o el puerto HTTPS de desarrollo.
        var apiBaseUrl = Environment.GetEnvironmentVariable("ERP_API_BASE_URL") ?? "https://localhost:7180/";
        var settings = new FrontendSettings(new Uri(apiBaseUrl.EndsWith('/') ? apiBaseUrl : apiBaseUrl + "/"));
        services.AddSingleton(settings);

        // La URI de retorno se valida en memoria y debe estar registrada en la API.
        var redirectPort = int.TryParse(Environment.GetEnvironmentVariable("ERP_OIDC_REDIRECT_PORT"), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            ? port
            : 7890;
        services.AddDesktopAuthentication(settings.ApiBaseUrl, redirectPort);

        services.AddSingleton<SessionState>();
        services.AddSingleton<DashboardRealtimeClient>();
        services.AddTransient<SessionHeadersHandler>();
        services.AddHttpClient<ErpApiClient>((sp, http) =>
            {
                http.BaseAddress = sp.GetRequiredService<FrontendSettings>().ApiBaseUrl;
                http.Timeout = TimeSpan.FromSeconds(30);
            })
            .AddHttpMessageHandler<SessionHeadersHandler>();

        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<PageFactory>();

        return builder.Build();
    }
}

public sealed record FrontendSettings(Uri ApiBaseUrl);
