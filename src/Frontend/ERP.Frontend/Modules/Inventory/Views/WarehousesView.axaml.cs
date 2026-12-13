using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class WarehousesView : UserControl
{
    public WarehousesView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<WarehousesViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }
}
