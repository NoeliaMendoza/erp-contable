using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Reporting.ViewModels;

namespace ERP.Frontend.Modules.Reporting.Views;

public partial class ReportingDashboardView : UserControl
{
    public ReportingDashboardView()
    {
        InitializeComponent();
        InventoryLiveRefresh.Bind<ReportingDashboardViewModel>(this, model => model.Live, model => model.IsBusy,
            (model, ct) => model.RefreshLiveAsync(ct));
    }

    private async void ExportExcel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ReportingDashboardViewModel viewModel)
        {
            return;
        }

        var report = await viewModel.CreateExcelExportAsync();
        if (report is null || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        try
        {
            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = report.FileName,
                DefaultExtension = "xlsx",
                FileTypeChoices =
                [
                    new FilePickerFileType("Libro de Excel")
                    {
                        Patterns = ["*.xlsx"],
                        MimeTypes = ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"],
                    },
                ],
            });

            if (file is null)
            {
                return;
            }

            await using var output = await file.OpenWriteAsync();
            await output.WriteAsync(report.Content.AsMemory());
            await output.FlushAsync();
            viewModel.SuccessMessage = $"Reporte guardado en {file.Name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            viewModel.ErrorMessage = "No se pudo guardar el archivo de Excel. Seleccione otra ubicación.";
        }
    }
}
