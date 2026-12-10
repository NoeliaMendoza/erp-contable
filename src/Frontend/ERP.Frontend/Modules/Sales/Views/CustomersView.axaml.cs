using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using ERP.Frontend.Modules.Inventory.Views;
using ERP.Frontend.Modules.Sales.ViewModels;

namespace ERP.Frontend.Modules.Sales.Views;

public partial class CustomersView : UserControl
{
    public CustomersView()
    {
        InitializeComponent();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private async void ChangeStatus(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CustomerItem customer } button
            || DataContext is not CustomersViewModel { CanWrite: true, IsBusy: false } model)
            return;

        var action = customer.ToggleLabel;
        if (await InventoryStatusDialog.AskAsync(button, $"{action} cliente", customer.Name, action))
            await model.ConfirmToggleCommand.ExecuteAsync(customer);
    }
}
