using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Accounting.ViewModels;

namespace ERP.Frontend.Modules.Accounting.Views;

public partial class TrialBalanceView : UserControl
{
    public TrialBalanceView() => InitializeComponent();

    private async void ExportExcel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrialBalanceViewModel viewModel)
        {
            await AccountingReportSaver.SaveAsync(this, viewModel, viewModel.CreateExcelExport(), "Balance de comprobación", message => viewModel.SuccessMessage = message);
        }
    }
}
