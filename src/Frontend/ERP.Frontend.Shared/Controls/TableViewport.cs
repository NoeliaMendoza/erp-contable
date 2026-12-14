using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace ERP.Frontend.Shared.Controls;

/// <summary>
/// Contenido de una tabla ancha dentro de un <see cref="ScrollViewer"/> horizontal. Ocupa todo el ancho visible
/// y nunca menos de <see cref="MinContentWidth"/>: en ventanas anchas la tabla se ve como siempre y en ventanas
/// angostas aparece la barra de desplazamiento horizontal en lugar de aplastar o cortar columnas.
/// </summary>
/// <example>
/// <code>
/// &lt;ScrollViewer HorizontalScrollBarVisibility="Auto" VerticalScrollBarVisibility="Disabled"&gt;
///   &lt;controls:TableViewport MinContentWidth="1060"&gt; ...encabezado y filas... &lt;/controls:TableViewport&gt;
/// &lt;/ScrollViewer&gt;
/// </code>
/// </example>
public sealed class TableViewport : Decorator
{
    public static readonly StyledProperty<double> MinContentWidthProperty =
        AvaloniaProperty.Register<TableViewport, double>(nameof(MinContentWidth));

    private ScrollViewer? _host;

    static TableViewport()
    {
        AffectsMeasure<TableViewport>(MinContentWidthProperty);
    }

    public double MinContentWidth
    {
        get => GetValue(MinContentWidthProperty);
        set => SetValue(MinContentWidthProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _host = this.FindAncestorOfType<ScrollViewer>();
        if (_host is not null)
        {
            _host.SizeChanged += OnHostSizeChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_host is not null)
        {
            _host.SizeChanged -= OnHostSizeChanged;
            _host = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnHostSizeChanged(object? sender, SizeChangedEventArgs e) => InvalidateMeasure();

    private double TargetWidth(double available)
    {
        var visible = _host is { Bounds.Width: > 0 } host ? host.Bounds.Width : available;
        if (double.IsInfinity(visible))
        {
            visible = 0;
        }

        return Math.Max(visible, MinContentWidth);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = TargetWidth(availableSize.Width);
        if (Child is null)
        {
            return new Size(width, 0);
        }

        Child.Measure(new Size(width, availableSize.Height));
        return new Size(width, Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
