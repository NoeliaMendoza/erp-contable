using Avalonia.Controls;
using ERP.Frontend.Modules.Sales.ViewModels;

namespace ERP.Frontend.Modules.Sales.Views;

public partial class SaleDetailView : UserControl
{
    public SaleDetailView()
    {
        InitializeComponent();
        Loaded += (_, _) => BackButton.Focus();
        Unloaded += (_, _) => (DataContext as SaleDetailViewModel)?.LoadCommand.Cancel();
    }
}
