using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class ProductionView : UserControl
{
    public ProductionView() => InitializeComponent();
    private ProductionViewModel? Vm => DataContext as ProductionViewModel;
    private void RequestCreate(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (Vm is not null) Vm.ConfirmCreate = true; }
    private void CancelCreate(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (Vm is not null) Vm.ConfirmCreate = false; }
    private void RequestComplete(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (Vm is not null) Vm.ConfirmComplete = true; }
    private void CancelComplete(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (Vm is not null) Vm.ConfirmComplete = false; }
    private void RequestCancel(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (Vm is not null) Vm.ConfirmCancel = true; }
    private void CancelCancel(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (Vm is not null) Vm.ConfirmCancel = false; }
    private void SelectOrder(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (Vm is not null && sender is Button { DataContext: ERP.Frontend.Modules.Inventory.ProductionOrderSummary order })
            Vm.SelectedOrder = order;
    }
}
