using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class StockView : UserControl
{
    public StockView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<StockViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }
}
