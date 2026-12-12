using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Accounting.ViewModels;

namespace ERP.Frontend.Modules.Accounting.Views;

public partial class GeneralLedgerView : UserControl
{
    public GeneralLedgerView() => InitializeComponent();

    private async void ExportExcel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GeneralLedgerViewModel viewModel)
        {
            await AccountingReportSaver.SaveAsync(this, viewModel, await viewModel.CreateExcelExportAsync(), "Libro mayor", message => viewModel.SuccessMessage = message);
        }
    }
}
