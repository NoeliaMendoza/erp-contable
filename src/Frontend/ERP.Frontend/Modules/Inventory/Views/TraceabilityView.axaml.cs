using Avalonia.Controls;
using ERP.Frontend.Modules.Inventory.ViewModels;

namespace ERP.Frontend.Modules.Inventory.Views;

public partial class TraceabilityView : UserControl
{
    public TraceabilityView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<TraceabilityViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }
}
