using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class PriceListsView : UserControl
{
    public PriceListsView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<PriceListsViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }

    private async void ChangeStatus(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PriceListRecord list } button
            || DataContext is not PriceListsViewModel { CanWrite: true, IsBusy: false } model)
            return;

        var action = list.StatusActionLabel;
        if (await InventoryStatusDialog.AskAsync(button, $"{action} lista de precios", list.Name, action))
        {
            model.AskToggleCommand.Execute(list);
            await model.ConfirmToggleCommand.ExecuteAsync(null);
        }
    }
}
