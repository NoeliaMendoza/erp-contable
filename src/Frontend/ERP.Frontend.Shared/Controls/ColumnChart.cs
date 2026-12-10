using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;

namespace ERP.Frontend.Shared.Controls;

/// <summary>Un punto de una serie: etiqueta del eje, valor y textos para el detalle al pasar el cursor.</summary>
public sealed record ChartPoint(string Label, double Value, string ValueLabel, string? Detail = null);

/// <summary>
/// Gráfico de columnas liviano, dibujado con los pinceles del tema (sin dependencias externas).
/// Muestra líneas guía con valores redondeados, etiquetas del eje que se espacian según el ancho
/// disponible y un recuadro con el detalle de la columna bajo el cursor.
/// </summary>
public sealed class ColumnChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<ChartPoint>?> PointsProperty =
        AvaloniaProperty.Register<ColumnChart, IReadOnlyList<ChartPoint>?>(nameof(Points));

    public static readonly StyledProperty<IBrush?> BarBrushProperty =
        AvaloniaProperty.Register<ColumnChart, IBrush?>(nameof(BarBrush), Brushes.SeaGreen);

    public static readonly StyledProperty<IBrush?> HighlightBrushProperty =
        AvaloniaProperty.Register<ColumnChart, IBrush?>(nameof(HighlightBrush), Brushes.DarkGreen);

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<ColumnChart, IBrush?>(nameof(GridBrush), Brushes.LightGray);

    public static readonly StyledProperty<IBrush?> AxisTextBrushProperty =
        AvaloniaProperty.Register<ColumnChart, IBrush?>(nameof(AxisTextBrush), Brushes.Gray);

    public static readonly StyledProperty<IBrush?> TooltipBackgroundProperty =
        AvaloniaProperty.Register<ColumnChart, IBrush?>(nameof(TooltipBackground), Brushes.Black);

    public static readonly StyledProperty<IBrush?> TooltipForegroundProperty =
        AvaloniaProperty.Register<ColumnChart, IBrush?>(nameof(TooltipForeground), Brushes.White);

    public static readonly StyledProperty<double> FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner<ColumnChart>();

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner<ColumnChart>();

    private const double TopInset = 12;
    private const double BottomInset = 24;
    private const int GridLines = 4;
    private int _hover = -1;

    static ColumnChart()
    {
        AffectsRender<ColumnChart>(PointsProperty, BarBrushProperty, HighlightBrushProperty, GridBrushProperty,
            AxisTextBrushProperty, TooltipBackgroundProperty, TooltipForegroundProperty, FontSizeProperty, FontFamilyProperty);
        ClipToBoundsProperty.OverrideDefaultValue<ColumnChart>(false);
    }

    public IReadOnlyList<ChartPoint>? Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public IBrush? BarBrush { get => GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }
    public IBrush? HighlightBrush { get => GetValue(HighlightBrushProperty); set => SetValue(HighlightBrushProperty, value); }
    public IBrush? GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public IBrush? AxisTextBrush { get => GetValue(AxisTextBrushProperty); set => SetValue(AxisTextBrushProperty, value); }
    public IBrush? TooltipBackground { get => GetValue(TooltipBackgroundProperty); set => SetValue(TooltipBackgroundProperty, value); }
    public IBrush? TooltipForeground { get => GetValue(TooltipForegroundProperty); set => SetValue(TooltipForegroundProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PointsProperty)
        {
            _hover = -1;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var index = HitTest(e.GetPosition(this));
        if (index != _hover)
        {
            _hover = index;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover != -1)
        {
            _hover = -1;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        // Fondo transparente para recibir el puntero en toda el área del gráfico.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var points = Points ?? [];
        var (max, step) = NiceScale(points.Count == 0 ? 0 : points.Max(p => p.Value));
        var plot = PlotArea(max, step);
        if (plot.Width <= 0 || plot.Height <= 0)
        {
            return;
        }

        var gridPen = new Pen(GridBrush, 1);
        for (var i = 0; i <= GridLines; i++)
        {
            var value = step * i;
            var y = Math.Round(plot.Bottom - (value / max * plot.Height)) + 0.5;
            context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text(AxisValue(value), AxisTextBrush);
            context.DrawText(label, new Point(plot.Left - label.Width - 8, y - (label.Height / 2)));
        }

        if (points.Count == 0)
        {
            return;
        }

        var slot = plot.Width / points.Count;
        var barWidth = Math.Clamp(slot * 0.62, 3, 34);
        var labelEvery = Math.Max(1, (int)Math.Ceiling(46 / slot));
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            var centre = plot.Left + (slot * i) + (slot / 2);
            if (point.Value > 0)
            {
                var height = Math.Max(2, point.Value / max * plot.Height);
                var bar = new Rect(centre - (barWidth / 2), plot.Bottom - height, barWidth, height);
                var radius = Math.Min(4, barWidth / 2);
                context.DrawRectangle(i == _hover ? HighlightBrush : BarBrush, null,
                    new RoundedRect(bar, new CornerRadius(radius, radius, 0, 0)));
            }

            if (i % labelEvery == 0 || i == _hover)
            {
                var label = Text(point.Label, AxisTextBrush);
                var x = Math.Clamp(centre - (label.Width / 2), plot.Left - 4, plot.Right - label.Width + 4);
                context.DrawText(label, new Point(x, plot.Bottom + 6));
            }
        }

        if (_hover >= 0 && _hover < points.Count)
        {
            DrawTooltip(context, points[_hover], plot.Left + (slot * _hover) + (slot / 2), plot);
        }
    }

    private void DrawTooltip(DrawingContext context, ChartPoint point, double centre, Rect plot)
    {
        var title = Text(point.Detail ?? point.Label, TooltipForeground, FontWeight.Normal);
        var value = Text(point.ValueLabel, TooltipForeground, FontWeight.SemiBold);
        var width = Math.Max(title.Width, value.Width) + 20;
        var height = title.Height + value.Height + 14;
        var barTop = plot.Bottom - (Math.Max(point.Value, 0) / NiceScale(Points!.Max(p => p.Value)).Max * plot.Height);
        var x = Math.Clamp(centre - (width / 2), 0, Math.Max(0, Bounds.Width - width));
        var y = Math.Max(0, barTop - height - 8);
        context.DrawRectangle(TooltipBackground, null, new RoundedRect(new Rect(x, y, width, height), 6));
        context.DrawText(title, new Point(x + 10, y + 7));
        context.DrawText(value, new Point(x + 10, y + 7 + title.Height));
    }

    private Rect PlotArea(double max, double step)
    {
        var widest = Enumerable.Range(0, GridLines + 1).Max(i => Text(AxisValue(step * i), AxisTextBrush).Width);
        var left = Math.Ceiling(widest) + 12;
        return new Rect(left, TopInset, Math.Max(0, Bounds.Width - left - 4), Math.Max(0, Bounds.Height - TopInset - BottomInset));
    }

    private int HitTest(Point position)
    {
        var points = Points;
        if (points is not { Count: > 0 })
        {
            return -1;
        }

        var (max, step) = NiceScale(points.Max(p => p.Value));
        var plot = PlotArea(max, step);
        if (position.X < plot.Left || position.X > plot.Right || position.Y < 0 || position.Y > plot.Bottom)
        {
            return -1;
        }

        var index = (int)((position.X - plot.Left) / (plot.Width / points.Count));
        return Math.Clamp(index, 0, points.Count - 1);
    }

    private FormattedText Text(string text, IBrush? brush, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle.Normal, weight), FontSize, brush ?? Brushes.Gray);

    /// <summary>Máximo del eje y paso de las líneas guía redondeados (1, 2, 2,5 o 5 por potencia de 10).</summary>
    internal static (double Max, double Step) NiceScale(double max)
    {
        if (max <= 0 || double.IsNaN(max))
        {
            return (GridLines, 1);
        }

        var raw = max / GridLines;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var normalized = raw / magnitude;
        var nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10;
        var step = nice * magnitude;
        return (step * GridLines, step);
    }

    private static string AxisValue(double value) => value switch
    {
        >= 1_000_000 => (value / 1_000_000).ToString("0.#", CultureInfo.CurrentCulture) + " M",
        >= 10_000 => (value / 1_000).ToString("0.#", CultureInfo.CurrentCulture) + " k",
        _ => value.ToString(value % 1 == 0 ? "N0" : "N1", CultureInfo.CurrentCulture),
    };
}
