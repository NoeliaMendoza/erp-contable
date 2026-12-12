using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Platform.ViewModels;

namespace ERP.Frontend.Modules.Platform.Views;

public partial class BranchesView : UserControl
{
    public BranchesView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<BranchesViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }
}
