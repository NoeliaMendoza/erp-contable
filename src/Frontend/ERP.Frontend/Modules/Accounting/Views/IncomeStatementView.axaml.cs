using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Accounting.ViewModels;

namespace ERP.Frontend.Modules.Accounting.Views;

public partial class IncomeStatementView : UserControl
{
    public IncomeStatementView() => InitializeComponent();

    private async void ExportExcel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is IncomeStatementViewModel viewModel)
        {
            await AccountingReportSaver.SaveAsync(this, viewModel, viewModel.CreateExcelExport(), "Estado de resultados",
                message => viewModel.SuccessMessage = message);
        }
    }
}
