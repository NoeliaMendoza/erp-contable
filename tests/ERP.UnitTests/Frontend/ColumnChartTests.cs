using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using ERP.Frontend.Shared.Controls;

namespace ERP.UnitTests.Frontend;

public sealed class ColumnChartTests
{
    [Theory]
    [InlineData(0, 4, 1)]
    [InlineData(-5, 4, 1)]
    [InlineData(349.09, 400, 100)]
    [InlineData(7, 8, 2)]
    [InlineData(9, 10, 2.5)]
    [InlineData(18, 20, 5)]
    [InlineData(35, 40, 10)]
    [InlineData(1.5, 2, 0.5)]
    public void Escala_redondea_el_maximo_y_el_paso_de_las_lineas_guia(double max, double expectedMax, double expectedStep)
    {
        var (niceMax, step) = ColumnChart.NiceScale(max);

        Assert.Equal(expectedMax, niceMax, 6);
        Assert.Equal(expectedStep, step, 6);
    }

    [Fact]
    public void Etiquetas_del_eje_abrevian_miles_y_millones()
    {
        using var culture = new CultureScope("es-EC");

        Assert.Equal("2,5 M", ColumnChart.AxisValue(2_500_000));
        Assert.Equal("12,5 k", ColumnChart.AxisValue(12_500));
        Assert.Equal("1.500", ColumnChart.AxisValue(1_500));
        Assert.Equal("2,5", ColumnChart.AxisValue(2.5));
        Assert.Equal("0", ColumnChart.AxisValue(0));
    }

    [Fact]
    public async Task Grafico_dibuja_columnas_y_resalta_la_que_esta_bajo_el_cursor()
    {
        await HeadlessUi.RunAsync(async () =>
        {
            var points = Enumerable.Range(1, 31)
                .Select(day => new ChartPoint($"{day:00}/12", day % 4 == 0 ? 0 : day * 10, $"USD {day * 10}", $"día {day}"))
                .ToList();
            var chart = new ColumnChart
            {
                Points = points,
                BarBrush = Brushes.Teal,
                HighlightBrush = Brushes.DarkSlateGray,
                GridBrush = Brushes.LightGray,
                AxisTextBrush = Brushes.Gray,
                TooltipBackground = Brushes.Black,
                TooltipForeground = Brushes.White,
                FontSize = 12,
                Width = 800,
                Height = 260,
            };
            var window = HeadlessUi.Show(chart, 900, 400);
            HeadlessUi.Render(window);

            var origin = chart.TranslatePoint(new Point(0, 0), window)!.Value;
            window.MouseMove(origin + new Point(400, 150), RawInputModifiers.None);
            await HeadlessUi.SettleAsync(50);
            HeadlessUi.Render(window);
            window.MouseMove(origin + new Point(795, 120), RawInputModifiers.None);
            HeadlessUi.Render(window);
            window.MouseMove(origin + new Point(2, 255), RawInputModifiers.None);
            window.MouseMove(origin + new Point(-50, -50), RawInputModifiers.None);
            HeadlessUi.Render(window);

            chart.Points = [];
            HeadlessUi.Render(window);
            window.MouseMove(origin + new Point(300, 100), RawInputModifiers.None);
            chart.Points = null;
            chart.Height = 10;
            HeadlessUi.Render(window);
            window.Close();
        });
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly System.Globalization.CultureInfo _previous = System.Globalization.CultureInfo.CurrentCulture;

        public CultureScope(string name) =>
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(name);

        public void Dispose() => System.Globalization.CultureInfo.CurrentCulture = _previous;
    }
}
