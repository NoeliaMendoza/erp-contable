using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ERP.Frontend.Modules.Inventory.Views;

namespace ERP.UnitTests.Frontend;

/// <summary>Pantallas pulidas para la entrega: Orvi flotante.</summary>
public sealed class PolishedScreensTests
{
    [Fact]
    public Task Orvi_flota_en_la_esquina_se_adapta_a_la_ventana_y_se_arrastra() => HeadlessUi.RunAsync(async () =>
    {
        var layer = new Canvas();
        var window = HeadlessUi.Show(layer, 1000, 700);
        HeadlessUi.Render(window);
        var orvi = new OrviChatPanel();
        orvi.FloatOver(layer);
        HeadlessUi.Render(window);

        // Esquina inferior derecha, con 16 px de margen y sin pasar el alto de la ventana.
        Assert.Equal(390, orvi.Width);
        Assert.Equal(668, orvi.Height);
        Assert.Equal(1000 - 390 - 16, Canvas.GetLeft(orvi));
        Assert.Equal(16, Canvas.GetTop(orvi));

        // Ventana más chica: se achica y sigue dentro.
        window.Width = 600;
        window.Height = 400;
        HeadlessUi.Render(window);
        await HeadlessUi.SettleAsync();
        Assert.Equal(368, orvi.Height);
        Assert.Equal(600 - 390 - 16, Canvas.GetLeft(orvi));

        // Se arrastra desde el encabezado y nunca sale de la ventana.
        var start = new Point(Canvas.GetLeft(orvi) + 150, Canvas.GetTop(orvi) + 20);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(-100, 0));
        window.MouseUp(start + new Point(-100, 0), MouseButton.Left);
        HeadlessUi.Render(window);
        Assert.Equal(600 - 390 - 16 - 100, Canvas.GetLeft(orvi));

        window.MouseDown(new Point(Canvas.GetLeft(orvi) + 150, Canvas.GetTop(orvi) + 20), MouseButton.Left);
        window.MouseMove(new Point(-5000, -5000));
        window.MouseUp(new Point(-5000, -5000), MouseButton.Left);
        Assert.Equal(0, Canvas.GetLeft(orvi));
        Assert.Equal(0, Canvas.GetTop(orvi));

        // Al cambiar el tamaño, la posición elegida por el usuario se respeta mientras quepa.
        window.Width = 640;
        HeadlessUi.Render(window);
        await HeadlessUi.SettleAsync();
        Assert.Equal(0, Canvas.GetLeft(orvi));

        orvi.Release();
        Assert.Empty(layer.Children);

        // Sin ventana principal se muestra dentro de la página, con tamaño fijo.
        var host = new Panel();
        orvi.ShowIn(host);
        Assert.Same(host, orvi.Parent);
        Assert.Equal(600, orvi.Height);
        orvi.Release();
        Assert.Empty(host.Children);
        window.Close();
    });
}
