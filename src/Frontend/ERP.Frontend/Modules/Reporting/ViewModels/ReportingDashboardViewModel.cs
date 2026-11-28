using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Reporting.ViewModels;

/// <summary>Resumen de la empresa activa usando únicamente consultas publicadas por Ventas e Inventario.</summary>
public sealed partial class ReportingDashboardViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private const int LowStockPageSize = 100;
    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");
    private readonly SalesApi _sales;
    private readonly InventoryApi _inventory;

    private static DateTimeOffset Today => new(DateTime.Today);

    public ReportingDashboardViewModel(SalesApi sales, InventoryApi inventory)
    {
        _sales = sales;
        _inventory = inventory;
        _ = LoadAsync();
    }

    public ObservableCollection<SalesReportItem> SalesRows { get; } = [];

    public ObservableCollection<StockItem> LowStockItems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedRangeLabel))]
    public partial DateTimeOffset? FromDate { get; set; } = Today.AddDays(-30);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedRangeLabel))]
    public partial DateTimeOffset? ToDate { get; set; } = Today;

    [ObservableProperty]
    public partial int Page { get; set; } = 1;

    [ObservableProperty]
    public partial int TotalPages { get; set; } = 1;

    [ObservableProperty]
    public partial string SalesTodayLabel { get; set; } = "—";

    [ObservableProperty]
    public partial string SalesMonthLabel { get; set; } = "—";

    [ObservableProperty]
    public partial string LowStockLabel { get; set; } = "—";

    [ObservableProperty]
    public partial string SelectedSalesTotalLabel { get; set; } = "—";

    [ObservableProperty]
    public partial string SelectedSalesCountLabel { get; set; } = "—";

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    public string SelectedRangeLabel => FromDate is { } from && ToDate is { } to
        ? $"{from:dd/MM/yyyy} – {to:dd/MM/yyyy}"
        : "Selecciona un periodo";

    public bool CanGoPrevious => Page > 1;

    public bool CanGoNext => Page < Math.Max(TotalPages, 1);

    partial void OnPageChanged(int value) => NotifyPaging();

    partial void OnTotalPagesChanged(int value) => NotifyPaging();

    private void NotifyPaging()
    {
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
    }

    [RelayCommand]
    private Task ApplyFiltersAsync() => LoadPageAsync(1);

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        FromDate = Today.AddDays(-30);
        ToDate = Today;
        return LoadPageAsync(1);
    }

    [RelayCommand]
    private Task LoadAsync() => LoadCurrentPageAsync();

    [RelayCommand]
    private Task NextPageAsync() => LoadPageAsync(Page + 1);

    [RelayCommand]
    private Task PreviousPageAsync() => LoadPageAsync(Page - 1);

    private Task LoadPageAsync(int page)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        Page = Math.Clamp(page, 1, Math.Max(TotalPages, 1));
        return LoadCurrentPageAsync();
    }

    private Task LoadCurrentPageAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        return RunAsync(LoadCoreAsync);
    }

    private async Task LoadCoreAsync()
    {
        var from = ToDateOnly(FromDate);
        var to = ToDateOnly(ToDate);

        if (from is null || to is null)
        {
            ErrorMessage = "Seleccione las fechas de inicio y fin del reporte.";
            return;
        }

        if (from > to)
        {
            ErrorMessage = "La fecha inicial no puede ser posterior a la fecha final.";
            return;
        }

        ClearLoadedData();

        var today = DateOnly.FromDateTime(DateTime.Today);
        var firstDayOfMonth = new DateOnly(today.Year, today.Month, 1);
        var todayTask = _sales.GetReportAsync(today, today, 1, 1);
        var monthTask = _sales.GetReportAsync(firstDayOfMonth, today, 1, 1);
        var selectedRangeTask = _sales.GetReportAsync(from.Value, to.Value, Page, PageSize);
        var lowStockTask = _inventory.GetStockAsync(
            warehouseId: null,
            page: 1,
            pageSize: LowStockPageSize,
            search: null,
            belowMinimum: true);

        await Task.WhenAll(todayTask, monthTask, selectedRangeTask, lowStockTask);

        var todayReport = await todayTask;
        var monthReport = await monthTask;
        var selectedRangeReport = await selectedRangeTask;
        var lowStockReport = await lowStockTask;

        SalesTodayLabel = FormatMoney(todayReport.Summary.Total);
        SalesMonthLabel = FormatMoney(monthReport.Summary.Total);
        LowStockLabel = FormatCount(lowStockReport.Items.TotalCount);
        SelectedSalesTotalLabel = selectedRangeReport.Summary.TotalLabel;
        SelectedSalesCountLabel = FormatCount(selectedRangeReport.Summary.Count, "venta", "ventas");

        foreach (var sale in selectedRangeReport.Items.Items)
        {
            SalesRows.Add(sale);
        }

        foreach (var item in lowStockReport.Items.Items)
        {
            LowStockItems.Add(item);
        }

        TotalPages = Math.Max(selectedRangeReport.Items.TotalPages, 1);
        SuccessMessage = $"Datos actualizados para {SelectedRangeLabel.ToLowerInvariant()}.";
    }

    private void ClearLoadedData()
    {
        SalesRows.Clear();
        LowStockItems.Clear();
        SalesTodayLabel = "—";
        SalesMonthLabel = "—";
        LowStockLabel = "—";
        SelectedSalesTotalLabel = "—";
        SelectedSalesCountLabel = "—";
        SuccessMessage = null;
    }

    private static DateOnly? ToDateOnly(DateTimeOffset? value) =>
        value is { } date ? DateOnly.FromDateTime(date.DateTime) : null;

    private static string FormatMoney(decimal value) => $"USD {value.ToString("N2", EcuadorCulture)}";

    private static string FormatCount(int count, string singular = "artículo", string plural = "artículos") =>
        $"{count.ToString("N0", EcuadorCulture)} {(count == 1 ? singular : plural)}";
}
