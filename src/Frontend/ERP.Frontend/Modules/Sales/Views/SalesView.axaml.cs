using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using ERP.Frontend.Modules.Sales.ViewModels;

namespace ERP.Frontend.Modules.Sales.Views;

public partial class SalesView : UserControl
{
    public SalesView()
    {
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private async void OpenWithholdings(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SaleResponse sale } || DataContext is not SalesViewModel { IsBusy: false } model)
            return;

        await model.OpenWithholdingsCommand.ExecuteAsync(sale);
        if (model.WithholdingSale == sale)
            Dispatcher.UIThread.Post(() => WithholdingPanel.BringIntoView(), DispatcherPriority.Loaded);
    }
}
