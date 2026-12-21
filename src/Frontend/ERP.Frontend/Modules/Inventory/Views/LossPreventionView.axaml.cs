using Avalonia.Controls;
using Avalonia.Threading;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class LossPreventionView : UserControl
{
    public LossPreventionView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<LossPreventionViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
        DataContextChanged += (_, _) =>
        {
            if (DataContext is LossPreventionViewModel model)
            {
                // Cada mensaje nuevo de la conversación lleva el chat al final.
                model.Chat.Messages.CollectionChanged += (_, _) =>
                    Dispatcher.UIThread.Post(() => ChatScroll.ScrollToEnd(), DispatcherPriority.Background);
            }
        };
    }
}
