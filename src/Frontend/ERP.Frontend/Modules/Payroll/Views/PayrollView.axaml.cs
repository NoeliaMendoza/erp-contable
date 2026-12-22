using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Payroll.ViewModels;

namespace ERP.Frontend.Modules.Payroll.Views;

public partial class PayrollView : UserControl
{
    public PayrollView()
    {
        InitializeComponent();
        // Los datos se refrescan solos cuando cambian, también si otra ventana registra una novedad o un rol.
        InventoryLiveRefresh.Bind<PayrollViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }

    private void ConfirmGenerate(object? sender, RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmGenerate = true; }

    private void CancelGenerate(object? sender, RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmGenerate = false; }

    private void ConfirmPost(object? sender, RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmPost = true; }

    private void CancelPost(object? sender, RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmPost = false; }
}
