using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Reporting.ViewModels;

/// <summary>
/// Reportes de la empresa activa. Las consultas y los totales vienen del servidor;
/// el escritorio solo presenta, pagina y exporta los DTO recibidos.
/// </summary>
public sealed partial class ReportingDashboardViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private const int LowStockPageSize = 100;
    private const int ExportPageSize = 100;
    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");
    private readonly SalesApi _sales;
    private readonly InventoryApi _inventory;
    private readonly JournalReportApi? _journal;
    private readonly string? _companyName;

    /// <summary>Texto de las tarjetas mientras no hay datos cargados (sin guiones ni separadores).</summary>
    internal const string NoDataLabel = "Sin datos";

    /// <summary>Mensaje para el usuario cuando el servidor no publica el libro diario o el usuario no puede verlo.</summary>
    internal const string JournalUnavailableMessage = "El libro diario no está disponible para su usuario en esta empresa.";

    private static DateTimeOffset Today => new(DateTime.Today);

    public ReportingDashboardViewModel(SalesApi sales, InventoryApi inventory)
        : this(sales, inventory, null)
    {
    }

    public ReportingDashboardViewModel(SalesApi sales, InventoryApi inventory, JournalReportApi? journal,
        InventoryLiveRefresh? live = null, string? companyName = null)
    {
        Live = live ?? new();
        _sales = sales;
        _inventory = inventory;
        _journal = journal;
        _companyName = companyName;
        _ = LoadAsync();
    }

    /// <summary>Recarga los reportes cuando el servidor avisa por WebSocket de ventas, compras o inventario nuevos.</summary>
    public InventoryLiveRefresh Live { get; }

    internal Task RefreshLiveAsync(CancellationToken ct) => ct.IsCancellationRequested ? Task.CompletedTask : LoadCommand.ExecuteAsync(null);

    public ObservableCollection<SalesReportItem> SalesRows { get; } = [];

    public ObservableCollection<StockItem> LowStockItems { get; } = [];

    public ObservableCollection<JournalEntryReportItem> JournalRows { get; } = [];

    public ObservableCollection<LedgerReportItem> LedgerRows { get; } = [];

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
    public partial int JournalPage { get; set; } = 1;

    [ObservableProperty]
    public partial int JournalTotalPages { get; set; } = 1;

    [ObservableProperty]
    public partial int JournalTotalCount { get; set; }

    [ObservableProperty]
    public partial string SalesTodayLabel { get; set; } = NoDataLabel;

    [ObservableProperty]
    public partial string SalesMonthLabel { get; set; } = NoDataLabel;

    [ObservableProperty]
    public partial string LowStockLabel { get; set; } = NoDataLabel;

    [ObservableProperty]
    public partial string SelectedSalesTotalLabel { get; set; } = NoDataLabel;

    [ObservableProperty]
    public partial string SelectedSalesCountLabel { get; set; } = NoDataLabel;

    [ObservableProperty]
    public partial bool JournalEndpointAvailable { get; set; }

    [ObservableProperty]
    public partial string? JournalMessage { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    public string SelectedRangeLabel => FromDate is { } from && ToDate is { } to
        ? $"del {from.ToString("dd/MM/yyyy", EcuadorCulture)} al {to.ToString("dd/MM/yyyy", EcuadorCulture)}"
        : "Selecciona un periodo";

    public string JournalPageLabel =>
        $"Página {JournalPage} de {Math.Max(JournalTotalPages, 1)}, {FormatCount(JournalTotalCount, "asiento", "asientos")}";

    public bool CanGoPrevious => Page > 1;

    public bool CanGoNext => Page < Math.Max(TotalPages, 1);

    public bool CanGoPreviousJournal => JournalPage > 1;

    public bool CanGoNextJournal => JournalPage < Math.Max(JournalTotalPages, 1);

    public bool IsJournalEmpty => JournalEndpointAvailable && JournalRows.Count == 0 && !IsBusy;

    public bool IsLedgerEmpty => JournalEndpointAvailable && LedgerRows.Count == 0 && !IsBusy;

    partial void OnPageChanged(int value) => NotifyPaging();

    partial void OnTotalPagesChanged(int value) => NotifyPaging();

    partial void OnJournalPageChanged(int value) => NotifyJournalPaging();

    partial void OnJournalTotalPagesChanged(int value) => NotifyJournalPaging();

    private void NotifyPaging()
    {
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
    }

    private void NotifyJournalPaging()
    {
        OnPropertyChanged(nameof(CanGoPreviousJournal));
        OnPropertyChanged(nameof(CanGoNextJournal));
        OnPropertyChanged(nameof(JournalPageLabel));
    }

    [RelayCommand]
    private Task ApplyFiltersAsync()
    {
        JournalPage = 1;
        return LoadPageAsync(1);
    }

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        FromDate = Today.AddDays(-30);
        ToDate = Today;
        JournalPage = 1;
        return LoadPageAsync(1);
    }

    [RelayCommand]
    private Task LoadAsync() => LoadCurrentPageAsync();

    [RelayCommand]
    private Task NextPageAsync() => LoadPageAsync(Page + 1);

    [RelayCommand]
    private Task PreviousPageAsync() => LoadPageAsync(Page - 1);

    [RelayCommand]
    private Task NextJournalPageAsync() => LoadJournalPageAsync(JournalPage + 1);

    [RelayCommand]
    private Task PreviousJournalPageAsync() => LoadJournalPageAsync(JournalPage - 1);

    private Task LoadPageAsync(int page)
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        Page = Math.Clamp(page, 1, Math.Max(TotalPages, 1));
        return LoadCurrentPageAsync();
    }

    private Task LoadJournalPageAsync(int page)
    {
        if (IsBusy || _journal is null || !JournalEndpointAvailable)
        {
            return Task.CompletedTask;
        }

        JournalPage = Math.Clamp(page, 1, Math.Max(JournalTotalPages, 1));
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
        var journalTask = LoadJournalAsync(from.Value, to.Value);

        await Task.WhenAll(todayTask, monthTask, selectedRangeTask, lowStockTask, journalTask);

        var todayReport = await todayTask;
        var monthReport = await monthTask;
        var selectedRangeReport = await selectedRangeTask;
        var lowStockReport = await lowStockTask;
        var journalReport = await journalTask;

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
        ApplyJournalReport(journalReport);
        SuccessMessage = $"Datos actualizados {SelectedRangeLabel}.";
    }

    private async Task<JournalLoadResult> LoadJournalAsync(DateOnly from, DateOnly to)
    {
        if (_journal is null)
        {
            return JournalLoadResult.Unavailable(null);
        }

        try
        {
            var page = await _journal.ListAsync(JournalPage, PageSize, from, to);
            var all = await _journal.ListAllAsync(from, to);
            return JournalLoadResult.Available(page, all);
        }
        catch (ApiException ex) when (ex.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
        {
            return JournalLoadResult.Unavailable(JournalUnavailableMessage);
        }
    }

    private void ApplyJournalReport(JournalLoadResult result)
    {
        JournalRows.Clear();
        LedgerRows.Clear();
        JournalEndpointAvailable = result.Page is not null;
        JournalMessage = result.Message;

        if (result.Page is not { } page)
        {
            JournalPage = 1;
            JournalTotalPages = 1;
            JournalTotalCount = 0;
            NotifyJournalPaging();
            OnPropertyChanged(nameof(IsJournalEmpty));
            OnPropertyChanged(nameof(IsLedgerEmpty));
            return;
        }

        foreach (var entry in page.Items)
        {
            JournalRows.Add(entry);
        }

        JournalTotalCount = page.TotalCount;
        JournalTotalPages = Math.Max(1, PageCount(page.TotalCount, page.PageSize));
        if (page.Items.Count == 0 && JournalPage > JournalTotalPages)
        {
            JournalPage = JournalTotalPages;
        }

        foreach (var item in LedgerReportCalculator.FromEntries(result.AllEntries))
        {
            LedgerRows.Add(item);
        }

        NotifyJournalPaging();
        OnPropertyChanged(nameof(IsJournalEmpty));
        OnPropertyChanged(nameof(IsLedgerEmpty));
    }

    private void ClearLoadedData()
    {
        SalesRows.Clear();
        LowStockItems.Clear();
        JournalRows.Clear();
        LedgerRows.Clear();
        SalesTodayLabel = NoDataLabel;
        SalesMonthLabel = NoDataLabel;
        LowStockLabel = NoDataLabel;
        SelectedSalesTotalLabel = NoDataLabel;
        SelectedSalesCountLabel = NoDataLabel;
        JournalEndpointAvailable = false;
        JournalMessage = null;
        JournalTotalCount = 0;
        JournalTotalPages = 1;
        NotifyJournalPaging();
        OnPropertyChanged(nameof(IsJournalEmpty));
        OnPropertyChanged(nameof(IsLedgerEmpty));
        SuccessMessage = null;
    }

    /// <summary>Obtiene todas las páginas del periodo y prepara un libro Excel.</summary>
    public async Task<ReportingExportFile?> CreateExcelExportAsync()
    {
        if (IsBusy)
        {
            return null;
        }

        var from = ToDateOnly(FromDate);
        var to = ToDateOnly(ToDate);
        if (from is null || to is null)
        {
            ErrorMessage = "Seleccione las fechas de inicio y fin del reporte.";
            return null;
        }

        if (from > to)
        {
            ErrorMessage = "La fecha inicial no puede ser posterior a la fecha final.";
            return null;
        }

        ReportingExportFile? file = null;
        await RunAsync(async () =>
        {
            var sales = await LoadAllSalesAsync(from.Value, to.Value);
            var stock = await LoadAllStockAsync();
            IReadOnlyList<JournalEntryReportItem> journal = [];
            if (_journal is not null)
            {
                try
                {
                    journal = await _journal.ListAllAsync(from.Value, to.Value);
                }
                catch (ApiException ex) when (ex.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
                {
                    JournalMessage = JournalUnavailableMessage;
                }
            }

            var ledger = LedgerReportCalculator.FromEntries(journal);
            file = ExcelReportWriter.Create(new ReportingExportData(from.Value, to.Value, sales, stock, journal, ledger, _companyName));
            SuccessMessage = "Reporte Excel preparado para guardar.";
        });

        return file;
    }

    private async Task<IReadOnlyList<SalesReportItem>> LoadAllSalesAsync(DateOnly from, DateOnly to)
    {
        var rows = new List<SalesReportItem>();
        var page = 1;
        while (true)
        {
            var result = await _sales.GetReportAsync(from, to, page, ExportPageSize);
            rows.AddRange(result.Items.Items);
            if (page >= Math.Max(1, PageCount(result.Items.TotalCount, result.Items.PageSize))
                || result.Items.Items.Count == 0)
            {
                return rows;
            }

            page++;
        }
    }

    private async Task<IReadOnlyList<StockItem>> LoadAllStockAsync()
    {
        var rows = new List<StockItem>();
        var page = 1;
        while (true)
        {
            var result = await _inventory.GetStockAsync(null, page, ExportPageSize, null, true);
            rows.AddRange(result.Items.Items);
            if (page >= Math.Max(1, PageCount(result.Items.TotalCount, result.Items.PageSize))
                || result.Items.Items.Count == 0)
            {
                return rows;
            }

            page++;
        }
    }

    private static DateOnly? ToDateOnly(DateTimeOffset? value) =>
        value is { } date ? DateOnly.FromDateTime(date.DateTime) : null;

    private static string FormatMoney(decimal value) => $"USD {value.ToString("N2", EcuadorCulture)}";

    private static string FormatCount(int count, string singular = "artículo", string plural = "artículos") =>
        $"{count.ToString("N0", EcuadorCulture)} {(count == 1 ? singular : plural)}";

    private static int PageCount(int totalCount, int pageSize) =>
        pageSize <= 0 ? 1 : (int)Math.Ceiling(totalCount / (double)pageSize);

    private sealed record JournalLoadResult(
        PagedResult<JournalEntryReportItem>? Page,
        IReadOnlyList<JournalEntryReportItem> AllEntries,
        string? Message)
    {
        public static JournalLoadResult Available(
            PagedResult<JournalEntryReportItem> page,
            IReadOnlyList<JournalEntryReportItem> allEntries) => new(page, allEntries, null);

        public static JournalLoadResult Unavailable(string? message) => new(null, [], message);
    }
}
