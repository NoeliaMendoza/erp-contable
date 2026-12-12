using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

public sealed partial class FixedAssetsViewModel : ViewModelBase
{
    private readonly FixedAssetsApi _api;
    private readonly BudgetApi? _centersApi;

    public FixedAssetsViewModel(FixedAssetsApi api, SessionState session, BudgetApi? centersApi = null)
    {
        _api = api;
        _centersApi = centersApi;
        CanWrite = session.Can("accounting.fixed-assets.write");
        CanPost = session.Can("accounting.fixed-assets.post");
        CanReconcile = session.Can("accounting.fixed-assets.reconcile");
        CanReverse = session.Can("accounting.fixed-assets.reverse");
        var now = DateTime.Today;
        Year = now.Year;
        Month = now.Month;
        AcquisitionDate = now;
        DisposalDate = now;
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanWrite { get; }
    public bool CanPost { get; }
    public bool CanReconcile { get; }
    public bool CanReverse { get; }
    public ObservableCollection<FixedAssetItem> Assets { get; } = [];
    public ClientPager<FixedAssetItem> AssetsPage => _assetsPage ??= new(Assets, 15);
    private ClientPager<FixedAssetItem>? _assetsPage;
    public ObservableCollection<AssetDepreciationPreviewItem> PreviewRows { get; } = [];
    public ObservableCollection<AssetDepreciationItem> PostedRows { get; } = [];
    public ObservableCollection<FixedAssetReconciliationItem> Reconciliation { get; } = [];

    /// <summary>Centros activos para asignar al activo; el primero es «Sin centro».</summary>
    public ObservableCollection<CostCenterChoice> CostCenters { get; } = [new(null, "Sin centro")];

    public bool HasCostCenters => CostCenters.Count > 1;

    public bool IsDisposing => SelectedAsset is not null;

    public bool HasPreview => PreviewRows.Count > 0;

    public bool HasPosted => PostedRows.Count > 0;

    public bool HasReconciliation => Reconciliation.Count > 0;

    public string PeriodLabel => Month is >= 1 and <= 12
        ? $"{CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(Month)} de {Year}"
        : string.Empty;

    [ObservableProperty] public partial string? SuccessMessage { get; set; }

    [ObservableProperty] public partial CostCenterChoice? SelectedCostCenter { get; set; }

    partial void OnSelectedCostCenterChanged(CostCenterChoice? value) => CostCenterId = value?.Id?.ToString() ?? string.Empty;

    partial void OnSelectedAssetChanged(FixedAssetItem? value) => OnPropertyChanged(nameof(IsDisposing));

    partial void OnYearChanged(int value) => OnPropertyChanged(nameof(PeriodLabel));

    partial void OnMonthChanged(int value) => OnPropertyChanged(nameof(PeriodLabel));

    [ObservableProperty] public partial string Code { get; set; } = string.Empty;
    [ObservableProperty] public partial string Description { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsLand { get; set; }
    [ObservableProperty] public partial DateTime? AcquisitionDate { get; set; }
    [ObservableProperty] public partial string AcquisitionCost { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResidualValue { get; set; } = "0";
    [ObservableProperty] public partial int UsefulLifeMonths { get; set; } = 12;
    [ObservableProperty] public partial string AssetAccountCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string AccumulatedDepreciationAccountCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string DepreciationExpenseAccountCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string DisposalGainAccountCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string DisposalLossAccountCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string CostCenterId { get; set; } = string.Empty;
    [ObservableProperty] public partial int Year { get; set; }
    [ObservableProperty] public partial int Month { get; set; }
    [ObservableProperty] public partial FixedAssetItem? SelectedAsset { get; set; }
    [ObservableProperty] public partial AssetDepreciationPreviewItem? SelectedPreview { get; set; }
    [ObservableProperty] public partial string DisposalReason { get; set; } = string.Empty;
    [ObservableProperty] public partial string Proceeds { get; set; } = "0";
    [ObservableProperty] public partial DateTime? DisposalDate { get; set; }

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        Assets.Clear();
        foreach (var asset in await _api.ListAsync()) Assets.Add(asset);
        await LoadPeriodAsync();
        await LoadCentersAsync();
    });

    private async Task LoadCentersAsync()
    {
        if (_centersApi is null || CostCenters.Count > 1)
        {
            return;
        }

        try
        {
            var page = await _centersApi.CentersAsync(1, 100, null, true);
            foreach (var center in page.Items) CostCenters.Add(new CostCenterChoice(center.Id, center.Display));
        }
        catch (ApiException)
        {
            // Sin permiso para leer centros: el activo se registra sin centro.
        }

        OnPropertyChanged(nameof(HasCostCenters));
    }

    [RelayCommand]
    private Task CreateAsync() => RunAsync(async () =>
    {
        if (AcquisitionDate is not { } date || !decimal.TryParse(AcquisitionCost, NumberStyles.Number, CultureInfo.InvariantCulture, out var cost)
            || !decimal.TryParse(ResidualValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var residual))
        {
            ErrorMessage = "Revise la fecha, el costo y el valor residual del activo.";
            return;
        }
        Guid? center = Guid.TryParse(CostCenterId, out var id) ? id : null;
        await _api.CreateAsync(new
        {
            code = Code,
            description = Description,
            isLand = IsLand,
            acquisitionDate = DateOnly.FromDateTime(date),
            acquisitionCost = cost,
            residualValue = residual,
            usefulLifeMonths = IsLand ? 0 : UsefulLifeMonths,
            assetAccountCode = AssetAccountCode,
            accumulatedDepreciationAccountCode = AccumulatedDepreciationAccountCode,
            depreciationExpenseAccountCode = DepreciationExpenseAccountCode,
            disposalGainAccountCode = DisposalGainAccountCode,
            disposalLossAccountCode = DisposalLossAccountCode,
            costCenterId = center,
        });
        SuccessMessage = $"Activo {Code} registrado.";
        Code = Description = AcquisitionCost = string.Empty;
        SelectedCostCenter = null;
        await LoadAssetsAsync();
        await LoadPeriodAsync();
    });

    [RelayCommand]
    private Task PreviewAsync() => RunAsync(LoadPeriodAsync);

    [RelayCommand]
    private Task PostAsync(AssetDepreciationPreviewItem? row) => row is null ? Task.CompletedTask : RunAsync(async () =>
    {
        await _api.PostDepreciationAsync(row.AssetId, Year, Month);
        SuccessMessage = $"Depreciación de {row.AssetCode} contabilizada.";
        await LoadPeriodAsync();
        await LoadAssetsAsync();
    });

    [RelayCommand]
    private void SelectAsset(FixedAssetItem? asset) => SelectedAsset = asset;

    [RelayCommand]
    private void CancelDisposal() => SelectedAsset = null;

    [RelayCommand]
    private Task DisposeAsync()
    {
        if (SelectedAsset is not { } asset)
        {
            return Task.CompletedTask;
        }

        if (DisposalDate is not { } date || !decimal.TryParse(Proceeds, NumberStyles.Number, CultureInfo.InvariantCulture, out var proceeds))
        {
            ErrorMessage = "Indique la fecha de la baja y el valor recibido, con punto decimal.";
            return Task.CompletedTask;
        }

        return RunAsync(async () =>
        {
            await _api.DisposeAsync(asset.Id, Guid.NewGuid(), DateOnly.FromDateTime(date), DisposalReason, proceeds);
            DisposalReason = string.Empty;
            SelectedAsset = null;
            SuccessMessage = $"Baja del activo {asset.Code} registrada.";
            await LoadAssetsAsync();
        });
    }

    [RelayCommand]
    private Task ReconcileAsync() => RunAsync(async () =>
    {
        Reconciliation.Clear();
        foreach (var row in await _api.ReconcileAsync()) Reconciliation.Add(row);
        OnPropertyChanged(nameof(HasReconciliation));
    });

    private async Task LoadAssetsAsync()
    {
        Assets.Clear();
        foreach (var asset in await _api.ListAsync()) Assets.Add(asset);
    }

    private async Task LoadPeriodAsync()
    {
        PreviewRows.Clear();
        PostedRows.Clear();
        foreach (var row in await _api.PreviewAsync(Year, Month)) PreviewRows.Add(row);
        foreach (var row in await _api.DepreciationsAsync(Year, Month)) PostedRows.Add(row);
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(HasPosted));
    }
}
