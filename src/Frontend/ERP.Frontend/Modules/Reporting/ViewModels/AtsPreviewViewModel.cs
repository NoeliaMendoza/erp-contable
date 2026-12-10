using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Reporting.ViewModels;

public sealed partial class AtsPreviewViewModel(AtsApi api) : ViewModelBase
{
    [ObservableProperty] public partial DateTimeOffset? Period { get; set; } = new DateTimeOffset(DateTime.Today);
    [ObservableProperty] public partial AtsPreview? Preview { get; private set; }
    [ObservableProperty] public partial bool PeriodReviewed { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }

    partial void OnPeriodChanged(DateTimeOffset? oldValue, DateTimeOffset? newValue)
    {
        if (oldValue?.Year == newValue?.Year && oldValue?.Month == newValue?.Month)
            return;
        PeriodReviewed = false;
        Preview = null;
    }

    partial void OnPeriodReviewedChanged(bool value) => Preview = null;

    /// <summary>Documentos del ATS en páginas de 10 (un mes puede traer cientos).</summary>
    public ClientPager<AtsPreviewDocument> DocumentsPage { get; } = new(10);

    partial void OnPreviewChanged(AtsPreview? value) => DocumentsPage.SetSource(value?.Documents);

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
        SuccessMessage = null;
        var reviewed = PeriodReviewed;
        return RunAsync(async () =>
        {
            var result = await api.PreviewAsync(period.Year, period.Month, reviewed);
            if (PeriodReviewed == reviewed && Period is { } current && current.Year == period.Year && current.Month == period.Month)
                Preview = result;
        });
    }

    internal async Task<byte[]?> ExportAsync(AtsPreview preview)
    {
        if (IsBusy || !PeriodReviewed || !preview.CanExport || !ReferenceEquals(Preview, preview))
            return null;

        SuccessMessage = null;
        byte[]? content = null;
        await RunAsync(async () =>
        {
            content = await api.ExportAsync(preview.From.Year, preview.From.Month);
        });
        return content;
    }
}
