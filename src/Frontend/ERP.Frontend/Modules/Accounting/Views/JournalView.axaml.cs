using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Reporting;

namespace ERP.Frontend.Modules.Accounting.Views;

public partial class JournalView : UserControl
{
    public JournalView() => InitializeComponent();

    private async void ExportExcel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not JournalViewModel viewModel)
        {
            return;
        }

        var report = await viewModel.CreateExcelExportAsync();
        if (report is null)
        {
            return;
        }

        try
        {
            var name = await ExcelFileSaver.SaveAsync(this, report);
            if (name is not null)
            {
                viewModel.SuccessMessage = $"Libro diario guardado en {name}.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            viewModel.ErrorMessage = "No se pudo guardar el archivo de Excel. Elija otra ubicación.";
        }
    }
}
