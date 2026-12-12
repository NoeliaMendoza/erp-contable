using Avalonia.Controls;
using ERP.Frontend.Modules.Reporting;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Accounting.Views;

/// <summary>Guarda la hoja de Excel de un reporte contable y avisa el resultado en su pantalla.</summary>
internal static class AccountingReportSaver
{
    /// <summary>Abre el diálogo de guardado; las pruebas lo reemplazan porque sin pantalla no hay diálogo.</summary>
    internal static Func<Control, ReportingExportFile, Task<string?>> Save { get; set; } = ExcelFileSaver.SaveAsync;

    public static async Task SaveAsync(Control owner, ViewModelBase viewModel, ReportingExportFile? report, string reportName, Action<string> notify)
    {
        if (report is null)
        {
            return;
        }

        try
        {
            var name = await Save(owner, report);
            if (name is not null)
            {
                notify($"{reportName} guardado en {name}.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            viewModel.ErrorMessage = "No se pudo guardar el archivo de Excel. Elija otra ubicación.";
        }
    }
}
