using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

/// <summary>Movimiento del kardex en el que participa el lote o la serie consultada.</summary>
public sealed record TraceMovement(KardexEntry Entry, decimal QuantityIn, decimal QuantityOut)
{
    public string DateLabel => Entry.MovementDate.ToString("dd/MM/yyyy", InventoryFormats.Ecuador);

    public string SourceLabel => Entry.Source;

    public string InLabel => QuantityIn == 0 ? string.Empty : QuantityIn.ToString("#,##0.####", InventoryFormats.Ecuador);

    public string OutLabel => QuantityOut == 0 ? string.Empty : QuantityOut.ToString("#,##0.####", InventoryFormats.Ecuador);

    // El kardex registra la venta como «invoice»; se acepta también «sale» por compatibilidad.
    public bool IsSale => Entry.SourceModule == "sales" && Entry.SourceDocumentType is "invoice" or "sale";

    public bool IsPurchase => Entry.SourceModule == "purchases" && Entry.SourceDocumentType == "receipt";

    public string OpenLabel => IsSale ? "Ver venta" : IsPurchase ? "Ver compra" : "Ver documento";
}

/// <summary>Resumen de la compra de origen, leído de la API de Compras.</summary>
public sealed record TracePurchaseSummary(Guid Id, string Number, string SupplierName, DateOnly PurchaseDate, string Status, decimal TotalCost);

/// <summary>
/// Lotes y series de los artículos con trazabilidad: saldos por bodega, vencimientos y el recorrido de cada
/// lote o serie por compras, ventas, devoluciones y ajustes, con acceso al documento de origen.
/// </summary>
public sealed partial class TraceabilityViewModel : ViewModelBase
{
    private const int KardexPageSize = 100;
    private const int MaxKardexPages = 20;
    private const int MaxProductPages = 20;

    private readonly InventoryApi _api;
    private readonly ErpApiClient? _sources;
    private readonly bool _canReadSales;
    private readonly bool _canReadPurchases;
    private bool _loadingFilters;
    private int _version;

    public TraceabilityViewModel(InventoryApi api, SessionState session, ErpApiClient? sources = null,
        InventoryLiveRefresh? live = null)
    {
        _api = api;
        _sources = sources;
        _canReadSales = session.Can("sales.invoices.read");
        _canReadPurchases = session.Can("purchases.documents.read");
        Live = live ?? new();
        _ = LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Abre el detalle de una venta (lo asigna el shell para volver luego a esta pantalla).</summary>
    public Action<Guid>? OpenSale { get; set; }

    /// <summary>Recarga los saldos cuando el servidor avisa por WebSocket que cambió el inventario.</summary>
    public InventoryLiveRefresh Live { get; }

    public ObservableCollection<ProductItem> Products { get; } = [];
    public ObservableCollection<WarehouseItem> Warehouses { get; } = [];
    public ObservableCollection<StockLotItem> Lots { get; } = [];
    public ObservableCollection<ProductSerialItem> Serials { get; } = [];
    public ObservableCollection<TraceMovement> Movements { get; } = [];

    public ClientPager<StockLotItem> LotsPage => _lotsPage ??= new(Lots, 15);
    private ClientPager<StockLotItem>? _lotsPage;

    public ClientPager<ProductSerialItem> SerialsPage => _serialsPage ??= new(Serials, 15);
    private ClientPager<ProductSerialItem>? _serialsPage;

    public ClientPager<TraceMovement> MovementsPage => _movementsPage ??= new(Movements, 10);
    private ClientPager<TraceMovement>? _movementsPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLotProduct), nameof(IsSerialProduct), nameof(HasProduct), nameof(ModeLabel))]
    public partial ProductItem? SelectedProduct { get; set; }

    [ObservableProperty]
    public partial WarehouseItem? SelectedWarehouse { get; set; }

    [ObservableProperty]
    public partial bool OnlyAvailable { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrace))]
    public partial string? TraceTitle { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceDetail))]
    public partial string? SourceDetail { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LotsSummary))]
    public partial int ExpiredCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LotsSummary))]
    public partial int ExpiringCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LotsSummary))]
    public partial decimal TotalValue { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLotsEmpty), nameof(ShowSerialsEmpty))]
    public partial bool HasLoadedBalances { get; private set; }

    public bool HasProducts => Products.Count > 0;
    public bool ShowNoProducts => !IsBusy && !HasProducts && ErrorMessage is null;
    public bool HasProduct => SelectedProduct is not null;
    public bool IsLotProduct => SelectedProduct?.TrackingMode == "Lot";
    public bool IsSerialProduct => SelectedProduct?.TrackingMode == "Serial";
    public bool ShowLotsEmpty => IsLotProduct && HasLoadedBalances && Lots.Count == 0;
    public bool ShowSerialsEmpty => IsSerialProduct && HasLoadedBalances && Serials.Count == 0;
    public bool HasTrace => TraceTitle is not null;
    public bool HasSourceDetail => SourceDetail is not null;
    public bool ShowMovementsEmpty => HasTrace && !IsBusy && Movements.Count == 0;

    public string ModeLabel => SelectedProduct?.TrackingMode switch
    {
        "Lot" => "Control por lote y vencimiento",
        "Serial" => "Control por número de serie",
        _ => string.Empty,
    };

    public string LotsSummary =>
        $"{Lots.Count} lote(s), {ExpiringCount} por vencer, {ExpiredCount} vencido(s), valor USD {TotalValue.ToString("N2", InventoryFormats.Ecuador)}";

    public string SerialsSummary =>
        $"{Serials.Count} serie(s), {Serials.Count(s => s.IsAvailable)} disponible(s)";

    partial void OnSelectedProductChanged(ProductItem? value) => ReloadBalances();

    partial void OnSelectedWarehouseChanged(WarehouseItem? value) => ReloadBalances();

    partial void OnOnlyAvailableChanged(bool value) => ReloadBalances();

    private void ReloadBalances()
    {
        if (!_loadingFilters)
        {
            _ = LoadBalancesCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private Task LoadAsync() => RunAsync(async () =>
    {
        var warehouses = await _api.ListWarehousesAsync();
        var products = new List<ProductItem>();
        for (var page = 1; page <= MaxProductPages; page++)
        {
            var result = await _api.ListProductsAsync(page, 100, null, null, true);
            products.AddRange(result.Items.Where(p => p.TracksInventory && p.TrackingMode is "Lot" or "Serial"));
            if (page >= result.TotalPages)
            {
                break;
            }
        }

        _loadingFilters = true;
        try
        {
            var previousProduct = SelectedProduct?.Id;
            var previousWarehouse = SelectedWarehouse?.Id;
            Warehouses.Clear();
            foreach (var warehouse in warehouses.Where(w => w.IsActive))
            {
                Warehouses.Add(warehouse);
            }

            Products.Clear();
            foreach (var product in products.OrderBy(p => p.Name, StringComparer.CurrentCulture))
            {
                Products.Add(product);
            }

            SelectedWarehouse = Warehouses.FirstOrDefault(w => w.Id == previousWarehouse)
                ?? Warehouses.FirstOrDefault(w => w.IsDefault) ?? Warehouses.FirstOrDefault();
            SelectedProduct = Products.FirstOrDefault(p => p.Id == previousProduct) ?? Products.FirstOrDefault();
        }
        finally
        {
            _loadingFilters = false;
        }

        OnPropertyChanged(nameof(HasProducts));
        OnPropertyChanged(nameof(ShowNoProducts));
        await FetchBalancesAsync(CancellationToken.None);
    });

    [RelayCommand]
    private Task LoadBalancesAsync() => RunAsync(() => FetchBalancesAsync(CancellationToken.None));

    internal Task RefreshLiveAsync(CancellationToken ct) => RunAsync(() => FetchBalancesAsync(ct));

    private async Task FetchBalancesAsync(CancellationToken ct)
    {
        var version = ++_version;
        ClearTrace();
        if (SelectedProduct is not { } product)
        {
            ApplyLots([]);
            ApplySerials([]);
            HasLoadedBalances = false;
            return;
        }

        if (product.TrackingMode == "Lot")
        {
            var lots = await _api.GetLotsAsync(product.Id, SelectedWarehouse?.Id, OnlyAvailable, ct);
            if (version != _version)
            {
                return;
            }

            ApplySerials([]);
            ApplyLots(lots.Lots.Select(l => l with { AsOfDate = lots.AsOfDate }).ToList());
        }
        else
        {
            var serials = await _api.GetSerialsAsync(product.Id, SelectedWarehouse?.Id, OnlyAvailable ? "Available" : null, ct);
            if (version != _version)
            {
                return;
            }

            ApplyLots([]);
            ApplySerials(serials.Serials.OrderBy(s => s.SerialNumber, StringComparer.Ordinal).ToList());
        }

        HasLoadedBalances = true;
    }

    private void ApplyLots(IReadOnlyList<StockLotItem> lots)
    {
        Lots.Clear();
        foreach (var lot in lots)
        {
            Lots.Add(lot);
        }

        ExpiredCount = lots.Count(l => l.IsExpired);
        ExpiringCount = lots.Count(l => l.IsExpiringSoon);
        TotalValue = lots.Sum(l => l.TotalValue);
        OnPropertyChanged(nameof(LotsSummary));
        OnPropertyChanged(nameof(ShowLotsEmpty));
    }

    private void ApplySerials(IReadOnlyList<ProductSerialItem> serials)
    {
        Serials.Clear();
        foreach (var serial in serials)
        {
            Serials.Add(serial);
        }

        OnPropertyChanged(nameof(SerialsSummary));
        OnPropertyChanged(nameof(ShowSerialsEmpty));
    }

    [RelayCommand]
    private Task TraceLotAsync(StockLotItem? lot)
    {
        if (lot is null || SelectedProduct is not { } product)
        {
            return Task.CompletedTask;
        }

        return TraceAsync(product.Id, lot.WarehouseId, $"Recorrido del lote {lot.LotCode}", entry =>
        {
            var quantity = entry.Lots?.Where(l => l.LotCode == lot.LotCode).Sum(l => l.Quantity) ?? 0m;
            return quantity == 0m ? null : Split(entry, quantity);
        });
    }

    [RelayCommand]
    private Task TraceSerialAsync(ProductSerialItem? serial)
    {
        if (serial is null || SelectedProduct is not { } product)
        {
            return Task.CompletedTask;
        }

        return TraceAsync(product.Id, serial.WarehouseId, $"Recorrido de la serie {serial.SerialNumber}", entry =>
            entry.Serials?.Any(s => s.SerialNumber == serial.SerialNumber) == true ? Split(entry, 1m) : null);
    }

    private static TraceMovement Split(KardexEntry entry, decimal quantity) =>
        entry.QuantityIn > 0 ? new(entry, quantity, 0m) : new(entry, 0m, quantity);

    private Task TraceAsync(Guid productId, Guid warehouseId, string title, Func<KardexEntry, TraceMovement?> match) =>
        RunAsync(async () =>
        {
            ClearTrace();
            TraceTitle = title;
            var found = new List<TraceMovement>();
            for (var page = 1; page <= MaxKardexPages; page++)
            {
                var kardex = await _api.GetKardexAsync(productId, warehouseId, page, KardexPageSize);
                found.AddRange(kardex.Entries.Items.Select(match).OfType<TraceMovement>());
                if (page >= kardex.Entries.TotalPages)
                {
                    break;
                }
            }

            foreach (var movement in found.OrderBy(m => m.Entry.MovementDate).ThenBy(m => m.Entry.Sequence))
            {
                Movements.Add(movement);
            }

            OnPropertyChanged(nameof(ShowMovementsEmpty));
        });

    [RelayCommand]
    private void CloseTrace() => ClearTrace();

    private void ClearTrace()
    {
        Movements.Clear();
        TraceTitle = null;
        SourceDetail = null;
        OnPropertyChanged(nameof(ShowMovementsEmpty));
    }

    [RelayCommand]
    private async Task OpenSourceAsync(TraceMovement? movement)
    {
        if (movement is null)
        {
            return;
        }

        SourceDetail = null;
        var entry = movement.Entry;
        if (movement.IsSale)
        {
            if (_canReadSales && OpenSale is { } open)
            {
                open(entry.SourceDocumentId);
                return;
            }

            SourceDetail = $"Venta {entry.SourceDocumentId:D}. No tiene permiso para abrir ventas.";
            return;
        }

        if (movement.IsPurchase && _canReadPurchases && _sources is { } sources)
        {
            await RunAsync(async () =>
            {
                var purchase = await sources.GetAsync<TracePurchaseSummary>($"api/v1/purchases/{entry.SourceDocumentId:D}");
                SourceDetail = $"Compra {purchase.Number}, proveedor {purchase.SupplierName}, fecha "
                    + $"{purchase.PurchaseDate.ToString("dd/MM/yyyy", InventoryFormats.Ecuador)}, total USD "
                    + purchase.TotalCost.ToString("N2", InventoryFormats.Ecuador);
            });
            return;
        }

        SourceDetail = $"{entry.Source}, documento {entry.SourceDocumentId:D}.";
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(ErrorMessage))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowNoProducts)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowMovementsEmpty)));
        }
    }
}
