using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Accounting;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

public sealed partial class FixedAssetsViewModel : ViewModelBase
{
    private readonly FixedAssetsApi _api;
    private readonly SessionState _session;

    public FixedAssetsViewModel(FixedAssetsApi api, SessionState session)
    {
        _api = api;
        _session = session;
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
    });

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
        Code = Description = AcquisitionCost = string.Empty;
        await LoadAssetsAsync();
        await LoadPeriodAsync();
    });

    [RelayCommand]
    private Task PreviewAsync() => RunAsync(LoadPeriodAsync);

    [RelayCommand]
    private Task PostAsync(AssetDepreciationPreviewItem? row) => row is null ? Task.CompletedTask : RunAsync(async () =>
    {
        await _api.PostDepreciationAsync(row.AssetId, Year, Month);
        await LoadPeriodAsync();
        await LoadAssetsAsync();
    });

    [RelayCommand]
    private void SelectAsset(FixedAssetItem? asset) => SelectedAsset = asset;

    [RelayCommand]
    private Task DisposeAsync() => SelectedAsset is null || DisposalDate is not { } date
        || !decimal.TryParse(Proceeds, NumberStyles.Number, CultureInfo.InvariantCulture, out var proceeds)
        ? Task.CompletedTask
        : RunAsync(async () =>
        {
            await _api.DisposeAsync(SelectedAsset.Id, Guid.NewGuid(), DateOnly.FromDateTime(date), DisposalReason, proceeds);
            DisposalReason = string.Empty;
            await LoadAssetsAsync();
        });

    [RelayCommand]
    private Task ReconcileAsync() => RunAsync(async () =>
    {
        Reconciliation.Clear();
        foreach (var row in await _api.ReconcileAsync()) Reconciliation.Add(row);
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
    }
}
