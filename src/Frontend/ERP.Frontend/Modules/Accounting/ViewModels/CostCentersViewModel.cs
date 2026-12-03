using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

public sealed partial class CostCentersViewModel : ViewModelBase
{
    private readonly BudgetApi _api;

    public CostCentersViewModel(BudgetApi api, SessionState session)
    {
        _api = api;
        CanWrite = session.Can("accounting.cost-centers.write");
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanWrite { get; }
    public ObservableCollection<CostCenterItem> Centers { get; } = [];
    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial bool IncludeInactive { get; set; }
    [ObservableProperty] public partial int Page { get; set; } = 1;
    [ObservableProperty] public partial int TotalPages { get; set; } = 1;
    [ObservableProperty] public partial string Code { get; set; } = string.Empty;
    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial CostCenterItem? Editing { get; set; }
    [ObservableProperty] public partial CostCenterItem? PendingToggle { get; set; }
    [ObservableProperty] public partial string? FormError { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    public string PageLabel => $"Página {Page} de {Math.Max(1, TotalPages)}";
    public bool CanGoPrevious => !IsBusy && Page > 1;
    public bool CanGoNext => !IsBusy && Page < TotalPages;
    public bool IsEmpty => !IsBusy && Centers.Count == 0 && ErrorMessage is null;

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) { return; }
        await RunAsync(async () =>
        {
            var result = await _api.CentersAsync(Page, 20, Search, IncludeInactive ? null : true);
            if (result.Items.Count == 0 && Page > 1)
            {
                Page = Math.Max(1, result.TotalPages);
                result = await _api.CentersAsync(Page, 20, Search, IncludeInactive ? null : true);
            }

            Centers.Clear();
            foreach (var center in result.Items) { Centers.Add(center); }
            TotalPages = result.TotalPages;
        });
        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand] private Task FilterAsync() { Page = 1; return LoadAsync(); }
    [RelayCommand] private Task PreviousAsync() { if (CanGoPrevious) { Page--; return LoadAsync(); } return Task.CompletedTask; }
    [RelayCommand] private Task NextAsync() { if (CanGoNext) { Page++; return LoadAsync(); } return Task.CompletedTask; }
    [RelayCommand] private void NewCenter() { if (IsBusy) { return; } Editing = null; Code = string.Empty; Name = string.Empty; FormError = null; }
    [RelayCommand]
    private void Edit(CostCenterItem? item)
    {
        if (!CanWrite || item is null || IsBusy) { return; }
        Editing = item; Code = item.Code; Name = item.Name; FormError = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanWrite || IsBusy) { return; }
        if (string.IsNullOrWhiteSpace(Code) || string.IsNullOrWhiteSpace(Name))
        {
            FormError = "Indique el código y el nombre del centro.";
            return;
        }

        FormError = null;
        SuccessMessage = null;
        var saved = false;
        await RunAsync(async () =>
        {
            await _api.SaveCenterAsync(Editing?.Id, new SaveCenterPayload(Code.Trim(), Name.Trim()));
            saved = true;
        });
        if (saved)
        {
            NewCenter();
            SuccessMessage = "Centro guardado.";
            await LoadAsync();
        }
    }

    [RelayCommand] private void RequestToggle(CostCenterItem? item) { if (CanWrite && !IsBusy) { PendingToggle = item; } }
    [RelayCommand] private void CancelToggle() => PendingToggle = null;
    [RelayCommand]
    private async Task ConfirmToggleAsync()
    {
        if (!CanWrite || IsBusy || PendingToggle is not { } center) { return; }
        var saved = false;
        await RunAsync(async () => { await _api.StatusAsync(center.Id, !center.IsActive); saved = true; });
        if (saved) { PendingToggle = null; await LoadAsync(); }
    }
}
