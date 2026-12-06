using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ERP.Frontend.Modules.Reporting.ViewModels;

namespace ERP.Frontend.Modules.Reporting.Views;

public partial class AtsPreviewView : UserControl
{
    public AtsPreviewView() => InitializeComponent();

    private async void ExportXml(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AtsPreviewViewModel { Preview: { CanExport: true } preview } model ||
            TopLevel.GetTopLevel(this) is not { } topLevel)
            return;

        try
        {
            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = FormattableString.Invariant($"ats-{preview.From:yyyy-MM}.xml"),
                DefaultExtension = "xml",
                FileTypeChoices = [new FilePickerFileType("Anexo ATS XML") { Patterns = ["*.xml"], MimeTypes = ["application/xml"] }],
            });
            if (file is null || await model.ExportAsync(preview) is not { } content)
                return;

            await using var output = await file.OpenWriteAsync();
            if (output.CanSeek)
                output.SetLength(0);
            await output.WriteAsync(content);
            await output.FlushAsync();
            model.SuccessMessage = $"ATS guardado en {file.Name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            model.ErrorMessage = "No se pudo guardar el XML del ATS. Seleccione otra ubicación.";
        }
    }
}
