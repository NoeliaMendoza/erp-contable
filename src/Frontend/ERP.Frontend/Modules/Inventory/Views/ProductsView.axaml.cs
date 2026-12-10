using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class ProductsView : UserControl
{
    public ProductsView()
    {
        InitializeComponent();
        RevealWhenOpened(EditorPanel, SkuField);
        RevealWhenOpened(VariantPanel);
        RevealWhenOpened(AvailabilityPanel);
        InventoryLiveRefresh.Bind<ProductsViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }

    private async void ChangeStatus(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProductItem product } button
            || DataContext is not ProductsViewModel { CanWrite: true, IsBusy: false } model)
            return;

        var action = product.StatusActionLabel;
        if (await InventoryStatusDialog.AskAsync(button, $"{action} artículo", product.Name, action))
        {
            model.AskToggleCommand.Execute(product);
            await model.ConfirmToggleCommand.ExecuteAsync(null);
        }
    }

    private static void RevealWhenOpened(Control panel, Control? focusTarget = null)
    {
        panel.PropertyChanged += (_, change) =>
        {
            if (change.Property != IsVisibleProperty || !panel.IsVisible)
                return;

            Dispatcher.UIThread.Post(() =>
            {
                if (!panel.IsEffectivelyVisible)
                    return;

                panel.BringIntoView(new Rect(0, 0, 1, 1));
                focusTarget?.Focus();
            }, DispatcherPriority.Loaded);
        };
    }
}
