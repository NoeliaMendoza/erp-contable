using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Platform.ViewModels;

namespace ERP.Frontend.Modules.Platform.Views;

public partial class MembershipRolesView : UserControl
{
    public MembershipRolesView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<MembershipRolesViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }
}
