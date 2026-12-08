using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ERP.Frontend.Modules.Purchases.ViewModels;

namespace ERP.Frontend.Modules.Purchases.Views;

public partial class PayablesView : UserControl
{
    public PayablesView() => InitializeComponent();

    private async void OpenStatement(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SupplierBalance supplier } || DataContext is not PayablesViewModel model)
            return;

        await model.OpenStatementCommand.ExecuteAsync(supplier);
        if (model.StatementSupplier == supplier)
            Dispatcher.UIThread.Post(() => StatementPanel.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void OpenPaymentForm(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: PayableDocument document } || DataContext is not PayablesViewModel model)
            return;

        model.BeginPaymentCommand.Execute(document);
        if (model.Paying == document)
            Dispatcher.UIThread.Post(() => PaymentForm.BringIntoView(), DispatcherPriority.Loaded);
    }
}
