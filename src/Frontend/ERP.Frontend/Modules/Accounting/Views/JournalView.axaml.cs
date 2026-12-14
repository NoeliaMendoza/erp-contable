using Avalonia.Controls;
using Avalonia.Interactivity;
using ERP.Frontend.Modules.Accounting.ViewModels;
using ERP.Frontend.Modules.Reporting;

namespace ERP.Frontend.Modules.Accounting.Views;

public partial class JournalView : UserControl
{
    public JournalView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is JournalViewModel model)
            {
                model.PropertyChanged += (_, e) =>
                {
                    // Lleva a la vista el resumen del documento de origen recién consultado.
                    if (e.PropertyName == nameof(JournalViewModel.Source) && model.Source is not null)
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => SourcePanel.BringIntoView(),
                            Avalonia.Threading.DispatcherPriority.Background);
                    }
                };
            }
        };
    }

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
