using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ERP.Frontend.Shared.Controls;

/// <summary>
/// Apila en una sola columna un <see cref="Grid"/> de dos columnas (listado y formulario lateral, o dos paneles)
/// cuando la ventana es angosta, por ejemplo a 1366 × 768 con el escalado de Windows al 125 %.
/// <para>
/// Con <c>MinPrimaryWidth</c> se apila si la primera columna quedaría más angosta que ese valor. Sin él se apila
/// cuando alguna columna flexible del encabezado de una tabla (<c>Border.table-head</c>) de la primera columna
/// baja de 100 píxeles, que es cuando nombres y descripciones dejan de verse.
/// </para>
/// Al apilar, el segundo panel ocupa todo el ancho y queda debajo; si la vista avisa un cambio en la propiedad
/// <c>RevealOn</c> (por omisión <c>FormTitle</c>, que cambia al pulsar «Editar»), se desplaza hasta él.
/// </summary>
public static class ResponsiveSplit
{
    private const double MinStarWidth = 100;

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<Grid, bool>("IsEnabled", typeof(ResponsiveSplit));

    public static readonly AttachedProperty<double> MinPrimaryWidthProperty =
        AvaloniaProperty.RegisterAttached<Grid, double>("MinPrimaryWidth", typeof(ResponsiveSplit), double.NaN);

    public static readonly AttachedProperty<string> RevealOnProperty =
        AvaloniaProperty.RegisterAttached<Grid, string>("RevealOn", typeof(ResponsiveSplit), "FormTitle");

    /// <summary>Indica si el Grid está apilado; solo lectura en la práctica, útil para pruebas.</summary>
    public static readonly AttachedProperty<bool> IsStackedProperty =
        AvaloniaProperty.RegisterAttached<Grid, bool>("IsStacked", typeof(ResponsiveSplit));

    private static readonly ConditionalWeakTable<Grid, State> States = new();

    static ResponsiveSplit()
    {
        IsEnabledProperty.Changed.AddClassHandler<Grid>((grid, e) =>
        {
            if (e.NewValue is true)
            {
                Attach(grid);
            }
        });
        MinPrimaryWidthProperty.Changed.AddClassHandler<Grid>((grid, e) =>
        {
            if (e.NewValue is double value && !double.IsNaN(value))
            {
                Attach(grid);
            }
        });
    }

    public static bool GetIsEnabled(Grid grid) => grid.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(Grid grid, bool value) => grid.SetValue(IsEnabledProperty, value);

    public static double GetMinPrimaryWidth(Grid grid) => grid.GetValue(MinPrimaryWidthProperty);

    public static void SetMinPrimaryWidth(Grid grid, double value) => grid.SetValue(MinPrimaryWidthProperty, value);

    public static string GetRevealOn(Grid grid) => grid.GetValue(RevealOnProperty);

    public static void SetRevealOn(Grid grid, string value) => grid.SetValue(RevealOnProperty, value);

    public static bool GetIsStacked(Grid grid) => grid.GetValue(IsStackedProperty);

    private static void Attach(Grid grid)
    {
        if (States.TryGetValue(grid, out _))
        {
            return;
        }

        var state = new State(grid);
        States.Add(grid, state);
        grid.SizeChanged += (_, _) => state.Schedule();
        grid.Loaded += (_, _) => state.Schedule();
        grid.DataContextChanged += (_, _) => state.Watch(grid.DataContext as INotifyPropertyChanged);
        state.Watch(grid.DataContext as INotifyPropertyChanged);
    }

    private sealed class State(Grid grid)
    {
        private List<(GridLength Width, double Min, double Max)> _columns = [];
        private List<(GridLength Height, double Min, double Max)> _rows = [];
        private double _rowSpacing;
        private List<(Control Control, double Width, HorizontalAlignment Alignment)> _secondary = [];
        private bool _stacked;
        private double _stackedAt;
        private bool _scheduled;
        private INotifyPropertyChanged? _model;

        public void Schedule()
        {
            if (_scheduled)
            {
                return;
            }

            // Espera a que las tablas internas terminen su propio acomodo antes de medir sus columnas.
            _scheduled = true;
            Dispatcher.UIThread.Post(() =>
            {
                _scheduled = false;
                Evaluate();
            }, DispatcherPriority.Background);
        }

        public void Watch(INotifyPropertyChanged? model)
        {
            if (_model is not null)
            {
                _model.PropertyChanged -= OnModelChanged;
            }

            _model = model;
            if (_model is not null)
            {
                _model.PropertyChanged += OnModelChanged;
            }
        }

        private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_stacked && e.PropertyName == GetRevealOn(grid) && _secondary.FirstOrDefault().Control is { } target)
            {
                Dispatcher.UIThread.Post(() => target.BringIntoView(), DispatcherPriority.Background);
            }
        }

        private void Evaluate()
        {
            var width = grid.Bounds.Width;
            if (width <= 0 || (!_stacked && grid.ColumnDefinitions.Count != 2))
            {
                return;
            }

            if (!_stacked)
            {
                if (IsTooNarrow(width))
                {
                    _stackedAt = width;
                    Apply(true);
                }
            }
            else if (width > _stackedAt + 1)
            {
                // Hay más espacio que cuando se apiló: vuelve a lado a lado y revisa de nuevo tras el acomodo.
                Apply(false);
                Schedule();
            }
        }

        private bool IsTooNarrow(double width)
        {
            var minPrimary = GetMinPrimaryWidth(grid);
            if (double.IsNaN(minPrimary))
            {
                return HasCollapsedStarColumn();
            }

            var secondary = SecondaryChildren().Select(c => c.Bounds.Width).DefaultIfEmpty(0).Max();
            return width - secondary - grid.ColumnSpacing < minPrimary;
        }

        private IEnumerable<Control> SecondaryChildren() =>
            grid.Children.Where(c => Grid.GetColumn(c) == 1 && c.IsVisible);

        private bool HasCollapsedStarColumn()
        {
            var visuals = grid.Children.Where(c => Grid.GetColumn(c) == 0 && c.IsEffectivelyVisible)
                .SelectMany(c => c.GetVisualDescendants().Prepend(c))
                .ToList();

            // Una tabla con ancho mínimo que ya necesita desplazarse también cuenta como falta de espacio.
            var scrollingTable = visuals.OfType<TableViewport>()
                .Any(t => t.IsEffectivelyVisible && t.FindAncestorOfType<ScrollViewer>() is { Bounds.Width: > 0 } host
                    && host.Bounds.Width + 1 < t.MinContentWidth);

            return scrollingTable || visuals.OfType<Border>()
                .Where(b => b.Classes.Contains("table-head") && b.IsEffectivelyVisible && b.Child is Grid)
                .Select(b => (Grid)b.Child!)
                .Any(head => head.ColumnDefinitions.Any(c => c.Width.IsStar && c.ActualWidth < MinStarWidth));
        }

        private void Apply(bool stack)
        {
            if (stack == _stacked)
            {
                return;
            }

            if (stack)
            {
                // Se guardan los valores y no las colecciones: una colección retirada del Grid no se puede reasignar.
                _columns = grid.ColumnDefinitions.Select(c => (c.Width, c.MinWidth, c.MaxWidth)).ToList();
                _rows = grid.RowDefinitions.Select(r => (r.Height, r.MinHeight, r.MaxHeight)).ToList();
                _rowSpacing = grid.RowSpacing;
                _secondary = SecondaryChildren().Concat(grid.Children.Where(c => Grid.GetColumn(c) == 1 && !c.IsVisible))
                    .Select(c => (c, c.Width, c.HorizontalAlignment)).ToList();
                grid.ColumnDefinitions = new ColumnDefinitions("*");
                grid.RowDefinitions = new RowDefinitions("Auto,Auto");
                grid.RowSpacing = grid.ColumnSpacing;
                foreach (var (control, _, _) in _secondary)
                {
                    Grid.SetColumn(control, 0);
                    Grid.SetRow(control, 1);
                    control.Width = double.NaN;
                    control.HorizontalAlignment = HorizontalAlignment.Stretch;
                }
            }
            else
            {
                var columns = new ColumnDefinitions();
                columns.AddRange(_columns.Select(c => new ColumnDefinition(c.Width) { MinWidth = c.Min, MaxWidth = c.Max }));
                var rows = new RowDefinitions();
                rows.AddRange(_rows.Select(r => new RowDefinition(r.Height) { MinHeight = r.Min, MaxHeight = r.Max }));
                grid.ColumnDefinitions = columns;
                grid.RowDefinitions = rows;
                grid.RowSpacing = _rowSpacing;
                foreach (var (control, width, alignment) in _secondary)
                {
                    Grid.SetColumn(control, 1);
                    Grid.SetRow(control, 0);
                    control.Width = width;
                    control.HorizontalAlignment = alignment;
                }
            }

            _stacked = stack;
            grid.SetValue(IsStackedProperty, stack);
        }
    }
}
