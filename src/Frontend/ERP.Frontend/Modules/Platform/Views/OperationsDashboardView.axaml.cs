using Avalonia.Controls;
using Avalonia.Layout;
using ERP.Frontend.Modules.Platform.ViewModels;

namespace ERP.Frontend.Modules.Platform.Views;

public partial class OperationsDashboardView : UserControl
{
    private const double CompactBreakpoint = 780;
    private const double StackedPanelsBreakpoint = 1100;
    private const double TwoColumnKpiBreakpoint = 1000;
    private OperationsDashboardViewModel? _active;
    private (bool Compact, bool StackPanels, bool TwoColumnKpis)? _mode;

    public OperationsDashboardView()
    {
        InitializeComponent();
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded)
            {
                Start();
            }
        };
        SizeChanged += (_, _) => UpdateLayoutMode();
    }

    private void Start()
    {
        Stop();
        _active = DataContext as OperationsDashboardViewModel;
        _active?.Activate();
        _mode = null;
        UpdateLayoutMode();
    }

    private void Stop()
    {
        _active?.Deactivate();
        _active = null;
    }

    /// <summary>
    /// Reacomoda el panel según el ancho: encabezado en dos filas en ventanas angostas, indicadores
    /// en dos columnas y tarjetas apiladas cuando no caben lado a lado.
    /// </summary>
    private void UpdateLayoutMode()
    {
        var width = Bounds.Width;
        if (width <= 0)
        {
            return;
        }

        var mode = (width < CompactBreakpoint, width < StackedPanelsBreakpoint, width < TwoColumnKpiBreakpoint);
        if (_active is not null)
        {
            _active.IsCompactLayout = mode.Item1;
        }

        if (_mode == mode)
        {
            return;
        }

        _mode = mode;
        var (compact, stackPanels, twoColumnKpis) = mode;

        HeaderGrid.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,Auto");
        Grid.SetColumn(PeriodHeaderBlock, compact ? 0 : 1);
        Grid.SetRow(PeriodHeaderBlock, compact ? 1 : 0);
        HeaderGrid.RowSpacing = compact ? 12 : 0;
        PeriodControlsWrap.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        PeriodRangeText.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;

        Control[] kpis = [KpiSales, KpiCount, KpiTax, KpiPending];
        KpiGrid.ColumnDefinitions = new ColumnDefinitions(twoColumnKpis ? "*,*" : "*,*,*,*");
        for (var i = 0; i < kpis.Length; i++)
        {
            Grid.SetColumn(kpis[i], twoColumnKpis ? i % 2 : i);
            Grid.SetRow(kpis[i], twoColumnKpis ? i / 2 : 0);
        }

        Stack(OverviewGrid, PendingCard, stackPanels);
        Stack(BottomGrid, CustomersCard, stackPanels);
    }

    private static void Stack(Grid grid, Control second, bool stack)
    {
        grid.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "1.75*,1*");
        Grid.SetColumn(second, stack ? 0 : 1);
        Grid.SetRow(second, stack ? 1 : 0);
        grid.RowSpacing = stack ? 16 : 0;
    }
}
