using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ERP.Frontend.Modules.Reporting;

/// <summary>Pide la ubicación al usuario y guarda un libro de Excel ya generado.</summary>
public static class ExcelFileSaver
{
    /// <summary>Devuelve el nombre del archivo guardado, o null si el usuario canceló.</summary>
    public static async Task<string?> SaveAsync(Control owner, ReportingExportFile report)
    {
        if (TopLevel.GetTopLevel(owner) is not { } topLevel)
        {
            return null;
        }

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
            return null;
        }

        await using var output = await file.OpenWriteAsync();
        await output.WriteAsync(report.Content.AsMemory());
        await output.FlushAsync();
        return file.Name;
    }
}
