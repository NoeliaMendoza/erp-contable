using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class UnitsView : UserControl
{
    public UnitsView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<UnitsViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }
}
