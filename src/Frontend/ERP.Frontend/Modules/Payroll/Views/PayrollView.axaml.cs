using Avalonia.Controls;
using ERP.Frontend.Modules.Payroll.ViewModels;

namespace ERP.Frontend.Modules.Payroll.Views;

public partial class PayrollView : UserControl
{
    public PayrollView() => InitializeComponent();
    private void ConfirmGenerate(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmGenerate = true; }
    private void CancelGenerate(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmGenerate = false; }
    private void ConfirmPost(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmPost = true; }
    private void CancelPost(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmPost = false; }
    private void SelectRun(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm && sender is Button { DataContext: ERP.Frontend.Modules.Payroll.PayrollRun run }) vm.SelectedRun = run; }
    private void ConfirmNovelty(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmNovelty = true; }
    private void CancelNovelty(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    { if (DataContext is PayrollViewModel vm) vm.ConfirmNovelty = false; }
}
