using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ERP.Frontend.Modules.Purchases.ViewModels;

namespace ERP.Frontend.Modules.Purchases.Views;

public partial class BankTreasuryView : UserControl
{
    public BankTreasuryView() => InitializeComponent();

    private async void OpenCsv(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not BankTreasuryViewModel model || TopLevel.GetTopLevel(this) is not { } window)
            return;

        try
        {
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Elegir extracto bancario",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Extracto CSV") { Patterns = ["*.csv"] }],
            });
            if (files.Count == 0) return;
            var file = files[0];
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            var buffer = new char[BankTreasuryViewModel.MaxCsvLength + 1];
            var count = await reader.ReadBlockAsync(buffer.AsMemory());
            await model.PreviewFileAsync(file.Name, new string(buffer, 0, count));
        }
        catch (IOException)
        {
            model.ErrorMessage = "No se pudo leer el extracto. Compruebe que el archivo esté disponible.";
        }
        catch (UnauthorizedAccessException)
        {
            model.ErrorMessage = "El sistema no permitió abrir el extracto seleccionado.";
        }
    }
}
