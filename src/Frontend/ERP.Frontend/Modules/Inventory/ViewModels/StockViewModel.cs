using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

/// <summary>
/// Existencias, kardex y ajustes de inventario para la bodega elegida.
/// </summary>
public sealed partial class StockViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private const int KardexPageSize = 50;
    private readonly InventoryApi _api;
    private readonly Guid? _initialWarehouse;
    private bool _loadingWarehouses;
    private Guid _adjustmentId;
    private string? _appliedSearch;
    private int _stockRequest;
    private int _kardexRequest;

    public StockViewModel(InventoryApi api, bool canAdjustStock = false, bool belowMinimumOnly = false,
        Guid? initialWarehouse = null, InventoryLiveRefresh? live = null)
    {
        _api = api;
        _initialWarehouse = initialWarehouse;
        Live = live ?? new();
        CanAdjustStock = canAdjustStock;
        BelowMinimumOnly = belowMinimumOnly;
        _ = InitializeAsync();
    }

    public bool CanAdjustStock { get; }
    public InventoryLiveRefresh Live { get; }
    public bool BelowMinimumOnly { get; }
    public string Title => BelowMinimumOnly ? "Existencias bajo mínimo" : "Existencias y toma física";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAdjustment))]
    [NotifyPropertyChangedFor(nameof(ShowStockList))]
    public partial StockItem? AdjustmentItem { get; set; }

    public bool HasAdjustment => AdjustmentItem is not null;

    [ObservableProperty]
    public partial bool AdjustmentIsIncrease { get; set; } = true;

    [ObservableProperty]
    public partial DateTime? AdjustmentDate { get; set; }

    [ObservableProperty]
    public partial string? AdjustmentQuantity { get; set; }

    [ObservableProperty]
    public partial string? AdjustmentUnitCost { get; set; }

    [ObservableProperty]
    public partial string? AdjustmentReason { get; set; }

    [ObservableProperty]
    public partial string? AdjustmentAccountCode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAdjustmentMessage))]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    public partial string? AdjustmentMessage { get; set; }

    public bool HasAdjustmentMessage => AdjustmentMessage is not null;

    public ObservableCollection<WarehouseItem> Warehouses { get; } = [];

    public ObservableCollection<StockItem> Items { get; } = [];

    public ObservableCollection<KardexEntry> KardexEntries { get; } = [];

    [ObservableProperty]
    public partial WarehouseItem? SelectedWarehouse { get; set; }

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial int Page { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStockPagination))]
    public partial int TotalPages { get; set; } = 1;

    partial void OnPageChanged(int value) => NotifyPaging();

    partial void OnTotalPagesChanged(int value) => NotifyPaging();

    private void NotifyPaging()
    {
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial int TotalCount { get; set; }

    [ObservableProperty]
    public partial string TotalValueLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotalValueCaption { get; set; } = "Valor total de la consulta";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKardex))]
    [NotifyPropertyChangedFor(nameof(ShowStockList), nameof(HasKardexPagination))]
    [NotifyPropertyChangedFor(nameof(ShowCounts))]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousKardex))]
    [NotifyPropertyChangedFor(nameof(CanGoNextKardex))]
    public partial Kardex? SelectedKardex { get; set; }

    public bool HasKardex => SelectedKardex is not null;
    public bool HasStockPagination => TotalPages > 1;
    public bool HasKardexPagination => SelectedKardex?.Entries.TotalPages > 1;
    public bool ShowStockList => !HasKardex && !HasCounts && !HasAdjustment;
    public bool ShowCounts => HasCounts && !HasKardex;
    public string KardexBackLabel => HasCounts ? "Volver al conteo" : "Volver a Existencias";
    public bool HasFeedback => IsBusy || ErrorMessage is not null || HasAdjustmentMessage;

    public bool CanGoPreviousKardex => SelectedKardex?.Entries.Page > 1;

    public bool CanGoNextKardex => SelectedKardex is { } kardex && kardex.Entries.Page < kardex.Entries.TotalPages;

    public bool CanGoPrevious => Page > 1;

    public bool CanGoNext => Page < Math.Max(TotalPages, 1);

    public bool IsEmpty => TotalCount == 0 && !IsBusy && ErrorMessage is null;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(ErrorMessage))
        {
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(HasFeedback));
        }
    }

    partial void OnSelectedWarehouseChanged(WarehouseItem? value)
    {
        if (_loadingWarehouses || value is null)
        {
            return;
        }

        SelectedKardex = null;
        KardexEntries.Clear();
        CloseAdjustment();
        CloseCounts();
        AdjustmentMessage = null;
        Page = 1;
        _ = LoadAsync();
    }

    private async Task InitializeAsync()
    {
        await RunAsync(async () =>
        {
            _loadingWarehouses = true;
            try
            {
                var warehouses = await _api.ListWarehousesAsync();
                Warehouses.Clear();
                foreach (var warehouse in warehouses)
                {
                    Warehouses.Add(warehouse);
                }

                SelectedWarehouse = Warehouses.FirstOrDefault(w => w.Id == _initialWarehouse)
                    ?? Warehouses.FirstOrDefault(w => w.IsDefault) ?? Warehouses.FirstOrDefault();
            }
            finally
            {
                _loadingWarehouses = false;
            }
        });

        await LoadAsync();
    }

    [RelayCommand]
    private Task LoadAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        _appliedSearch = Search;
        return RunAsync(() => LoadStockCoreAsync());
    }

    internal async Task RefreshLiveAsync(CancellationToken ct)
    {
        await LoadStockCoreAsync(ct);
        if (!IsBusy && SelectedKardex is { } kardex && !HasAdjustment)
            await LoadKardexCoreAsync(kardex.ProductId, kardex.Entries.Page,
                showLatest: kardex.Entries.Page >= kardex.Entries.TotalPages, ct: ct);
    }

    private async Task LoadStockCoreAsync(CancellationToken ct = default)
    {
        var request = ++_stockRequest;
        var warehouse = SelectedWarehouse?.Id;
        var page = Page;
        var search = _appliedSearch;
        bool? belowMinimum = BelowMinimumOnly ? true : null;
        var report = await _api.GetStockAsync(warehouse, page, PageSize, search, belowMinimum, ct);
        var validPage = Math.Clamp(page, 1, Math.Max(1, report.Items.TotalPages));
        if (validPage != page)
            report = await _api.GetStockAsync(warehouse, validPage, PageSize, search, belowMinimum, ct);
        ct.ThrowIfCancellationRequested();
        if (request != _stockRequest || warehouse != SelectedWarehouse?.Id || page != Page)
            return;

        Page = validPage;
        Items.Clear();
        foreach (var item in report.Items.Items)
        {
            Items.Add(item);
        }

        TotalCount = report.Items.TotalCount;
        TotalPages = report.Items.TotalPages;
        var totalValue = report.TotalValue ?? report.Items.Items.Sum(i => i.TotalValue);
        TotalValueLabel = totalValue.ToString("N2", CultureInfo.CurrentCulture);
        TotalValueCaption = report.TotalValue is not null || TotalPages <= 1
            ? "Valor total de la consulta (USD)"
            : "Subtotal de esta página (USD)";
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private Task SearchNowAsync() => GoToPageAsync(1);

    [RelayCommand]
    private Task ClearSearchAsync()
    {
        Search = null;
        return SearchNowAsync();
    }

    [RelayCommand]
    private Task NextPageAsync() => GoToPageAsync(Page + 1);

    [RelayCommand]
    private Task PreviousPageAsync() => GoToPageAsync(Page - 1);

    private Task GoToPageAsync(int page)
    {
        var target = Math.Clamp(page, 1, Math.Max(TotalPages, 1));
        if (target == Page && page != 1)
        {
            return Task.CompletedTask;
        }

        Page = target;
        return LoadAsync();
    }

    [RelayCommand]
    private void OpenAdjustment(StockItem item)
    {
        if (!CanAdjustStock || IsBusy || SelectedWarehouse is not { IsActive: true })
        {
            return;
        }

        CloseCounts();
        _adjustmentId = Guid.CreateVersion7();
        AdjustmentItem = item;
        AdjustmentIsIncrease = true;
        AdjustmentDate = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-5)).Date;
        AdjustmentQuantity = null;
        AdjustmentUnitCost = null;
        AdjustmentReason = null;
        AdjustmentAccountCode = null;
        AdjustmentMessage = null;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void CloseAdjustment() => AdjustmentItem = null;

    [RelayCommand]
    private async Task SaveAdjustmentAsync()
    {
        if (!CanAdjustStock || IsBusy || AdjustmentItem is not { } item || SelectedWarehouse is not { IsActive: true } warehouse)
        {
            return;
        }

        var reason = AdjustmentReason?.Trim();
        var account = AdjustmentAccountCode?.Trim();
        if (AdjustmentDate is not { } date || string.IsNullOrWhiteSpace(reason) || string.IsNullOrWhiteSpace(account))
        {
            ErrorMessage = "Indique la fecha contable, el motivo y el código de la cuenta de contrapartida.";
            return;
        }

        if (!TryReadDecimal(AdjustmentQuantity, out var quantity) || quantity <= 0m)
        {
            ErrorMessage = "Ingrese una cantidad mayor que cero con hasta cuatro decimales.";
            return;
        }

        decimal? unitCost = null;
        if (AdjustmentIsIncrease)
        {
            if (!TryReadDecimal(AdjustmentUnitCost, out var cost) || cost <= 0m)
            {
                ErrorMessage = "Ingrese un costo unitario mayor que cero con hasta cuatro decimales.";
                return;
            }

            unitCost = cost;
        }

        var direction = AdjustmentIsIncrease ? StockAdjustmentDirection.Entrada : StockAdjustmentDirection.Salida;
        var request = new SaveStockAdjustment(_adjustmentId, warehouse.Id, item.ProductId, direction,
            DateOnly.FromDateTime(date), quantity, unitCost, reason, account);
        await RunAsync(async () =>
        {
            var result = await _api.RegisterAdjustmentAsync(request);
            CloseAdjustment();
            CloseKardex();
            AdjustmentMessage = $"Ajuste registrado. Valor: USD {result.TotalCost:N2}. Asiento: {result.JournalEntryId:D}.";
        });

        if (HasAdjustment)
        {
            return;
        }

        await LoadAsync();
        if (ErrorMessage is null)
        {
            await LoadKardexAsync(item.ProductId, 1, showLatest: true);
        }
    }

    private static bool TryReadDecimal(string? text, out decimal value) =>
        decimal.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
        && decimal.Round(value, 4) == value;

    [RelayCommand]
    private Task ShowKardexAsync(StockItem item) => LoadKardexAsync(item.ProductId, 1);

    [RelayCommand]
    private Task PreviousKardexPageAsync() => CanGoPreviousKardex && SelectedKardex is { } kardex
        ? LoadKardexAsync(kardex.ProductId, kardex.Entries.Page - 1)
        : Task.CompletedTask;

    [RelayCommand]
    private Task NextKardexPageAsync() => CanGoNextKardex && SelectedKardex is { } kardex
        ? LoadKardexAsync(kardex.ProductId, kardex.Entries.Page + 1)
        : Task.CompletedTask;

    private Task LoadKardexAsync(Guid productId, int page, bool showLatest = false, Guid? movementId = null)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        return RunAsync(() => LoadKardexCoreAsync(productId, page, showLatest, movementId));
    }

    private async Task LoadKardexCoreAsync(Guid productId, int page, bool showLatest = false, Guid? movementId = null,
        CancellationToken ct = default)
    {
        var request = ++_kardexRequest;
        var warehouseId = SelectedWarehouse?.Id;
        var previousKardex = SelectedKardex;
        var kardex = await _api.GetKardexAsync(productId, warehouseId, page, KardexPageSize, movementId: movementId, ct: ct);
        if (showLatest && kardex.Entries.TotalPages > 1 && kardex.Entries.Page != kardex.Entries.TotalPages)
        {
            kardex = await _api.GetKardexAsync(productId, warehouseId, kardex.Entries.TotalPages, KardexPageSize, ct: ct);
        }

        ct.ThrowIfCancellationRequested();
        if (request != _kardexRequest || warehouseId != SelectedWarehouse?.Id || previousKardex != SelectedKardex)
        {
            return;
        }

        KardexEntries.Clear();
        foreach (var entry in kardex.Entries.Items)
        {
            KardexEntries.Add(entry);
        }

        SelectedKardex = kardex;
    }

    [RelayCommand]
    private void CloseKardex()
    {
        SelectedKardex = null;
        KardexEntries.Clear();
    }
}
