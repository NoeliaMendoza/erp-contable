using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using ERP.Frontend;

namespace ERP.UnitTests.Frontend;

/// <summary>Aplicación mínima con el tema del ERP para renderizar vistas sin ventana real.</summary>
public sealed class HeadlessTestApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Light;
        DataTemplates.Add(new ViewLocator());
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://ERP.UnitTests/"))
        {
            Source = new Uri("avares://ERP.Frontend.Shared/Styles/ErpTheme.axaml"),
        });
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Ejecuta código en el hilo de interfaz de una sesión de Avalonia compartida por las pruebas.</summary>
internal static class HeadlessUi
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(
        () => HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp), AvaloniaTestIsolationLevel.PerAssembly));

    public static Task RunAsync(Func<Task> action) =>
        Session.Value.Dispatch(async () =>
        {
            var culture = CultureInfo.GetCultureInfo("es-EC");
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            await action();
            return true;
        }, TestContext.Current.CancellationToken);

    /// <summary>Muestra el control en una ventana sin pantalla y procesa el diseño.</summary>
    public static Window Show(Control content, double width = 1366, double height = 900)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    /// <summary>Espera a que se cumpla la condición sin bloquear el hilo de interfaz.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - start > timeoutMs)
            {
                throw new TimeoutException("La condición esperada no se cumplió a tiempo.");
            }

            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
    }

    public static async Task SettleAsync(int ms = 150)
    {
        await Task.Delay(ms);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Renderiza la ventana completa para ejecutar el dibujo de los controles.</summary>
    public static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }
}
