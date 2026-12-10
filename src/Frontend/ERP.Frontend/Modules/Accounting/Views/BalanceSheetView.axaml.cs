using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Accounting.ViewModels;

namespace ERP.Frontend.Modules.Accounting.Views;

public partial class BalanceSheetView : UserControl
{
    public BalanceSheetView() => InitializeComponent();

    private async void ExportExcel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is BalanceSheetViewModel viewModel)
        {
            await AccountingReportSaver.SaveAsync(this, viewModel, viewModel.CreateExcelExport(), "Balance general", message => viewModel.SuccessMessage = message);
        }
    }
}
