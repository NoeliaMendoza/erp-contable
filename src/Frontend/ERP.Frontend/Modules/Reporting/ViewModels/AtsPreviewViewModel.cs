using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Reporting.ViewModels;

public sealed partial class AtsPreviewViewModel(AtsApi api) : ViewModelBase
{
    [ObservableProperty] public partial DateTimeOffset? Period { get; set; } = new DateTimeOffset(DateTime.Today);
    [ObservableProperty] public partial AtsPreview? Preview { get; private set; }

    partial void OnPeriodChanged(DateTimeOffset? value)
    {
        if (Preview is { } preview
            && (value is not { } selected || selected.Year != preview.From.Year || selected.Month != preview.From.Month))
            Preview = null;
    }

    [RelayCommand]
    private Task LoadAsync()
    {
        if (IsBusy) return Task.CompletedTask;
        if (Period is not { } period)
        {
            ErrorMessage = "Seleccione el mes y el año del ATS.";
            return Task.CompletedTask;
        }

        Preview = null;
        return RunAsync(async () =>
        {
            var result = await api.PreviewAsync(period.Year, period.Month);
            if (Period is { } current && current.Year == period.Year && current.Month == period.Month)
                Preview = result;
        });
    }
}
