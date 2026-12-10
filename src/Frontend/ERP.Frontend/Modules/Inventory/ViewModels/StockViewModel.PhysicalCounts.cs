using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ERP.Frontend.Modules.Inventory.ViewModels;

public sealed partial class StockViewModel
{
    private const int CountPageSize = 10;
    private Guid _countId;

    public ObservableCollection<PhysicalCountItem> Counts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCounts))]
    [NotifyPropertyChangedFor(nameof(ShowStockList))]
    [NotifyPropertyChangedFor(nameof(ShowCounts), nameof(KardexBackLabel))]
    [NotifyPropertyChangedFor(nameof(CanRegisterCount))]
    [NotifyPropertyChangedFor(nameof(CanApplyCount))]
    [NotifyPropertyChangedFor(nameof(SelectedCountHasDifference))]
    [NotifyPropertyChangedFor(nameof(SelectedCountHasSurplus))]
    [NotifyPropertyChangedFor(nameof(SelectedCountIsShortage))]
    [NotifyPropertyChangedFor(nameof(SelectedCountNoDifference))]
    public partial StockItem? CountProduct { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedCount))]
    [NotifyPropertyChangedFor(nameof(CanApplyCount))]
    [NotifyPropertyChangedFor(nameof(SelectedCountHasDifference))]
    [NotifyPropertyChangedFor(nameof(SelectedCountHasSurplus))]
    [NotifyPropertyChangedFor(nameof(SelectedCountIsShortage))]
    [NotifyPropertyChangedFor(nameof(SelectedCountNoDifference))]
    [NotifyPropertyChangedFor(nameof(ApplyCountButtonText))]
    public partial PhysicalCountItem? SelectedCount { get; set; }

    [ObservableProperty]
    public partial string? CountQuantity { get; set; }

    [ObservableProperty]
    public partial string? CountUnitCost { get; set; }

    [ObservableProperty]
    public partial string? CountAccountCode { get; set; }

    [ObservableProperty]
    public partial DateTime? CountDate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoPreviousCountPage))]
    [NotifyPropertyChangedFor(nameof(CanGoNextCountPage))]
    public partial int CountPage { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoNextCountPage))]
    [NotifyPropertyChangedFor(nameof(HasCountPagination))]
    public partial int CountTotalPages { get; set; } = 1;
    public bool HasCountPagination => CountTotalPages > 1;

    public bool HasCounts => CountProduct is not null;

    public bool HasSelectedCount => SelectedCount is not null;

    public bool CanRegisterCount => CanAdjustStock && CountProduct is { IsActive: true } && SelectedWarehouse is { IsActive: true };

    public bool CanApplyCount => CanRegisterCount && SelectedCount is { Pending: true };

    public bool SelectedCountHasDifference => CanApplyCount && SelectedCount is { HasDifference: true };

    public bool SelectedCountHasSurplus => CanApplyCount && SelectedCount is { HasSurplus: true };

    public bool SelectedCountIsShortage => CanApplyCount && SelectedCount is { HasShortage: true };

    public bool SelectedCountNoDifference => CanApplyCount && SelectedCount is { HasDifference: false };

    public string ApplyCountButtonText => SelectedCount is { HasDifference: true }
        ? "Aplicar ajuste del conteo"
        : "Confirmar conteo sin diferencias";

    public bool CanGoPreviousCountPage => CountPage > 1;

    public bool CanGoNextCountPage => CountPage < Math.Max(CountTotalPages, 1);

    partial void OnSelectedCountChanged(PhysicalCountItem? value)
    {
        CountDate = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-5)).Date;
        CountUnitCost = value is { HasSurplus: true, UnitCost: > 0m }
            ? value.UnitCost.ToString("0.####", CultureInfo.InvariantCulture)
            : null;
        CountAccountCode = null;
    }

    [RelayCommand]
    private async Task OpenCountsAsync(StockItem item)
    {
        if (IsBusy || SelectedWarehouse is null)
        {
            return;
        }

        CloseAdjustment();
        CloseCounts();
        ErrorMessage = null;
        CountProduct = item;
        _countId = Guid.CreateVersion7();
        await RunAsync(() => LoadCountsAsync(1));
    }

    [RelayCommand]
    private void CloseCounts()
    {
        CountProduct = null;
        SelectedCount = null;
        CountQuantity = null;
        CountUnitCost = null;
        CountAccountCode = null;
        Counts.Clear();
    }

    [RelayCommand]
    private void SelectCount(PhysicalCountItem item)
    {
        SelectedCount = item;
        ErrorMessage = null;
    }

    [RelayCommand]
    private Task ShowCountKardexAsync(PhysicalCountItem item) =>
        CountProduct is { } product && item.MovementId is { } movementId
            ? LoadKardexAsync(product.ProductId, 1, movementId: movementId)
            : Task.CompletedTask;

    [RelayCommand]
    private Task PreviousCountPageAsync() =>
        CanGoPreviousCountPage ? RunAsync(() => LoadCountsAsync(CountPage - 1)) : Task.CompletedTask;

    [RelayCommand]
    private Task NextCountPageAsync() =>
        CanGoNextCountPage ? RunAsync(() => LoadCountsAsync(CountPage + 1)) : Task.CompletedTask;

    [RelayCommand]
    private async Task RegisterCountAsync()
    {
        if (IsBusy || !CanRegisterCount || CountProduct is not { } product || SelectedWarehouse is not { } warehouse)
        {
            return;
        }

        if (!TryReadDecimal(CountQuantity, out var counted) || counted < 0m)
        {
            ErrorMessage = "Ingrese una cantidad contada no negativa con hasta cuatro decimales.";
            return;
        }

        await RunAsync(async () =>
        {
            var saved = await _api.RegisterPhysicalCountAsync(
                new SavePhysicalCount(_countId, warehouse.Id, product.ProductId, counted));
            _countId = Guid.CreateVersion7();
            CountQuantity = null;
            AdjustmentMessage = saved.HasDifference
                ? $"Conteo registrado con diferencia ({saved.DifferenceLabel}). Revíselo antes de aplicar el ajuste."
                : "Conteo registrado sin diferencias. Puede confirmarlo.";
            await LoadCountsAsync(1, saved.Id);
        });
    }

    [RelayCommand]
    private async Task ApplyCountAsync()
    {
        if (IsBusy || !CanApplyCount || SelectedCount is not { } count || CountProduct is not { } product)
        {
            return;
        }

        DateOnly? date = null;
        string? account = null;
        decimal? unitCost = null;

        if (count.HasDifference)
        {
            account = CountAccountCode?.Trim();
            if (CountDate is not { } day || string.IsNullOrWhiteSpace(account))
            {
                ErrorMessage = "Indique la fecha contable y el código de la cuenta de contrapartida.";
                return;
            }

            date = DateOnly.FromDateTime(day);
            if (count.HasSurplus)
            {
                if (!TryReadDecimal(CountUnitCost, out var cost) || cost <= 0m)
                {
                    ErrorMessage = "Ingrese un costo unitario mayor que cero con hasta cuatro decimales.";
                    return;
                }

                unitCost = cost;
            }
        }

        await RunAsync(async () =>
        {
            var applied = await _api.ApplyPhysicalCountAsync(count.Id, new ApplyPhysicalCount(date, account, unitCost));
            AdjustmentMessage = applied.MovementId is { } movementId
                ? $"Conteo aplicado ({applied.CostLabel}). Ajuste: {applied.AdjustmentId:D}. Movimiento: {movementId:D}. Asiento: {applied.JournalEntryId:D}."
                : "Conteo físico confirmado sin diferencias.";
            await LoadCountsAsync(CountPage, count.Id);
            await LoadStockCoreAsync();
            CountProduct = Items.FirstOrDefault(i => i.ProductId == product.ProductId) ?? product;

            if (applied.MovementId is { } appliedMovementId)
            {
                await LoadKardexCoreAsync(product.ProductId, 1, movementId: appliedMovementId);
            }
        });
    }

    private async Task LoadCountsAsync(int page, Guid? selectedId = null)
    {
        if (CountProduct is not { } product || SelectedWarehouse is not { } warehouse)
        {
            return;
        }

        var result = await _api.GetPhysicalCountsAsync(warehouse.Id, product.ProductId, page, CountPageSize);
        Counts.Clear();
        foreach (var count in result.Items)
        {
            Counts.Add(count);
        }

        CountPage = result.Page;
        CountTotalPages = Math.Max(result.TotalPages, 1);
        SelectedCount = selectedId is { } id
            ? Counts.FirstOrDefault(c => c.Id == id)
            : Counts.FirstOrDefault(c => c.Pending);
    }
}
