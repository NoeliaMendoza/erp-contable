using System.Globalization;
using System.Threading.Channels;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory;
using ERP.Frontend.Modules.Purchases;
using ERP.Frontend.Modules.Sales;
using ERP.Frontend.Shared.Api;
using ERP.Frontend.Shared.Controls;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;
using ERP.Frontend.Shell;
using FluentIcons.Common;

namespace ERP.Frontend.Modules.Platform.ViewModels;

public sealed record DashboardPeriod(string Name, int MonthOffset, bool Rolling = false)
{
    public override string ToString() => Name;
}

public sealed partial class DashboardPendingItem(
    int priority,
    string name,
    string context,
    string action,
    Icon icon,
    ICommand open) : ObservableObject
{
    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");

    public int Priority { get; } = priority;
    public string Name { get; } = name;
    public string Action { get; } = action;
    public Icon Icon { get; } = icon;
    public ICommand Open { get; } = open;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibilityLabel))]
    public partial string Context { get; set; } = context;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(Status),
        nameof(CountDisplay),
        nameof(RequiresAttention),
        nameof(IsClear),
        nameof(AccessibilityLabel))]
    public partial int? Count { get; set; }

    public string CountDisplay => Count switch
    {
        null => "—",
        var value => value.Value.ToString("N0", EcuadorCulture),
    };

    public string Status => Count switch
    {
        null => "Consultando…",
        0 => "Al día",
        1 => "1 por atender",
        var value => $"{value.Value.ToString("N0", EcuadorCulture)} por atender",
    };

    public bool RequiresAttention => Count > 0;
    public bool IsClear => Count == 0;
    public string AccessibilityLabel => $"{Name}: {Status}. {Context}. {Action}";
}

/// <summary>Cliente del período con su participación en las ventas, para el ranking del inicio.</summary>
public sealed record DashboardCustomerShare(int Rank, string Name, decimal Total, double Share, double Percent)
{
    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");

    public string TotalLabel => $"USD {Total.ToString("N2", EcuadorCulture)}";
    public string PercentLabel => $"{Percent.ToString("0.#", EcuadorCulture)} %";
}

internal sealed record DashboardSalesTrend(IReadOnlyList<SalesReportItem> Items, decimal PreviousTotal, int PreviousCount);

public sealed partial class OperationsDashboardViewModel : ViewModelBase
{
    private const int TrendPageSize = 100;
    private const int TrendMaxPages = 10;
    private const int TopCustomerLimit = 5;
    private const int RecentSalesLimit = 8;
    private const int PendingSampleSize = 50;
    private static readonly TimeZoneInfo Ecuador = TimeZoneInfo.FindSystemTimeZoneById("America/Guayaquil");
    private static readonly CultureInfo EcuadorCulture = CultureInfo.GetCultureInfo("es-EC");
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private readonly SessionState _session;
    private readonly Guid _tenantId;
    private readonly ErpApiClient _api;
    private readonly SalesApi _sales;
    private readonly InventoryApi _inventory;
    private readonly PurchasesApi _purchases;
    private readonly PageFactory _pages;
    private readonly IDashboardRealtime? _realtime;
    private readonly DashboardPendingItem? _overdue;
    private readonly DashboardPendingItem? _payables;
    private readonly DashboardPendingItem? _stock;
    private readonly Dictionary<Areas, string> _errors = [];

    private DashboardRun? _run;
    private (DateOnly From, DateOnly To) _range;
    private int _salesVersion;

    public OperationsDashboardViewModel(
        ErpApiClient api,
        SessionState session,
        PageFactory pages,
        IDashboardRealtime? realtime)
    {
        _session = session;
        _tenantId = session.TenantId ?? Guid.Empty;
        _api = api.ForTenant(_tenantId);
        _sales = new SalesApi(_api);
        _inventory = new InventoryApi(_api);
        _purchases = new PurchasesApi(_api);
        _pages = pages;
        _realtime = realtime;

        TenantName = string.IsNullOrWhiteSpace(session.TenantName) ? "Empresa activa" : session.TenantName;
        CanReadSales = session.EnabledFeatures.Contains("sales") && session.Can("sales.invoices.read");
        CanReadOverdue = CanReadSales && session.Can("sales.receivables.read");
        CanReadStock = session.EnabledFeatures.Contains("inventory") && session.Can("inventory.kardex.read");
        CanReadPayables = session.EnabledFeatures.Contains("purchases") && session.Can("purchases.documents.read");
        CanReadBranches = session.Can("platform.branches.read");
        CanReadTaxpayers = session.Can("platform.taxpayers.read");
        CanOpenCompanySettings = CanReadTaxpayers
            || session.Can("platform.tenant.manage")
            || session.Can("platform.audit.read");

        var pending = new List<DashboardPendingItem>();
        if (CanReadOverdue)
        {
            _overdue = new(
                priority: 1,
                name: "Facturas vencidas",
                context: "Ventas a crédito con plazo vencido",
                action: "Ver facturas vencidas",
                icon: Icon.Calendar,
                open: OpenOverdueCommand);
            pending.Add(_overdue);
        }

        if (CanReadPayables)
        {
            _payables = new(
                priority: 2,
                name: "Cuentas por pagar",
                context: "Obligaciones pendientes con proveedores",
                action: "Ver cuentas por pagar",
                icon: Icon.Document,
                open: OpenPayablesCommand);
            pending.Add(_payables);
        }

        if (CanReadStock)
        {
            _stock = new(
                priority: 3,
                name: "Existencias bajo mínimo",
                context: "Reposición en bodega principal",
                action: "Ver productos bajo mínimo",
                icon: Icon.Box,
                open: OpenStockCommand);
            pending.Add(_stock);
        }

        PendingItems = pending;
        SelectedPeriod = Periods[0];
        UpdatePendingSummary();
    }

    internal Action? ChangeTenant { get; set; }
    internal Action? OpenCompanySettings { get; set; }

    public IReadOnlyList<DashboardPeriod> Periods { get; } =
    [
        new("Este mes", 0),
        new("Mes anterior", -1),
        new("Últimos 30 días", 0, Rolling: true),
    ];

    public string TenantName { get; }
    public bool CanReadSales { get; }
    public bool CanReadOverdue { get; }
    public bool CanReadStock { get; }
    public bool CanReadPayables { get; }
    public bool CanReadBranches { get; }
    public bool CanReadTaxpayers { get; }
    public bool CanOpenCompanySettings { get; }
    public bool HasPendingSections => PendingItems.Count > 0;
    public bool HasOperations => CanReadSales || HasPendingSections;
    public bool HasCompanyDetails => CanReadBranches || CanReadTaxpayers;

    [ObservableProperty]
    public partial IReadOnlyList<DashboardPendingItem> PendingItems { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodContextLabel))]
    public partial DashboardPeriod SelectedPeriod { get; set; } = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeriodContextLabel))]
    public partial string PeriodLabel { get; set; } = string.Empty;

    public string PeriodContextLabel => string.IsNullOrEmpty(PeriodLabel)
        ? SelectedPeriod.Name
        : $"{SelectedPeriod.Name}, del {PeriodLabel}";

    [ObservableProperty]
    public partial string ConnectionLabel { get; set; } = "Conectando…";

    [ObservableProperty]
    public partial string ConnectionTooltip { get; set; } = "Estableciendo canal en tiempo real con el servidor…";

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial bool IsOffline { get; set; }

    [ObservableProperty]
    public partial bool IsInitialLoading { get; set; } = true;

    [ObservableProperty]
    public partial bool IsLoadingSales { get; set; }

    [ObservableProperty]
    public partial bool IsCompactLayout { get; set; }

    [ObservableProperty]
    public partial string PendingSummaryLabel { get; set; } = "Corte actual";

    [ObservableProperty]
    public partial bool HasAttentionPending { get; set; }

    [ObservableProperty]
    public partial bool AllPendingClear { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(SalesRows),
        nameof(SalesTotal),
        nameof(SalesSubtotal),
        nameof(SalesTaxTotal),
        nameof(SalesCount),
        nameof(RecentSalesCaption),
        nameof(ShowEmptySales),
        nameof(SalesCountValue),
        nameof(AverageTicket),
        nameof(SalesDeltaLabel),
        nameof(SalesDeltaUp),
        nameof(SalesDeltaDown),
        nameof(HasSalesDelta))]
    public partial SalesReport? Sales { get; set; }

    public StockReport? LowStock { get; private set; }

    /// <summary>Total facturado por día del período (con IVA), para el gráfico de columnas.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSalesTrend), nameof(ShowEmptyTrend), nameof(BestDayLabel))]
    public partial IReadOnlyList<ChartPoint> SalesTrend { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTopCustomers))]
    public partial IReadOnlyList<DashboardCustomerShare> TopCustomers { get; set; } = [];

    /// <summary>Total del período de comparación (mismo tramo del mes anterior, mes previo o 30 días previos).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SalesDeltaLabel), nameof(SalesDeltaUp), nameof(SalesDeltaDown), nameof(HasSalesDelta))]
    public partial decimal? PreviousSalesTotal { get; set; }

    [ObservableProperty]
    public partial int PendingAttentionCount { get; set; }

    public bool HasSalesTrend => SalesTrend.Any(point => point.Value > 0);
    public bool ShowEmptyTrend => SalesTrend.Count > 0 && !HasSalesTrend;
    public bool HasTopCustomers => TopCustomers.Count > 0;

    public string BestDayLabel => SalesTrend.Where(point => point.Value > 0).MaxBy(point => point.Value) is { } best
        ? $"Mejor día: {best.Detail}, USD {best.Value.ToString("N2", EcuadorCulture)}"
        : string.Empty;

    public string SalesCountValue => Sales?.Summary.Count.ToString("N0", EcuadorCulture) ?? "—";

    public string AverageTicket => Sales is { Summary.Count: > 0 } sales
        ? $"Ticket promedio USD {(sales.Summary.Total / sales.Summary.Count).ToString("N2", EcuadorCulture)}"
        : "Sin ventas para promediar";

    public string ComparisonName => SelectedPeriod switch
    {
        { Rolling: true } => "los 30 días previos",
        { MonthOffset: < 0 } => "el mes anterior",
        _ => "el mismo tramo del mes anterior",
    };

    /// <summary>Nombre corto del período de comparación, para que la etiqueta quepa en la tarjeta.</summary>
    public string ComparisonShortName => SelectedPeriod is { Rolling: true } ? "30 días previos" : "mes anterior";

    /// <summary>Detalle completo de la comparación, mostrado al pasar el mouse sobre la variación.</summary>
    public string SalesDeltaTip => $"Comparado con {ComparisonName}";

    public bool HasSalesDelta => Sales is not null && PreviousSalesTotal is not null;

    public bool SalesDeltaUp => HasSalesDelta && Sales!.Summary.Total > PreviousSalesTotal!.Value;

    public bool SalesDeltaDown => HasSalesDelta && Sales!.Summary.Total < PreviousSalesTotal!.Value;

    public string SalesDeltaLabel
    {
        get
        {
            if (!HasSalesDelta)
            {
                return string.Empty;
            }

            var current = Sales!.Summary.Total;
            var previous = PreviousSalesTotal!.Value;
            if (previous == 0m)
            {
                return current == 0m ? "Sin variación" : "Sin ventas para comparar";
            }

            var change = (current - previous) / previous * 100m;
            var sign = change > 0 ? "+" : string.Empty;
            return $"{sign}{change.ToString("0.#", EcuadorCulture)} % vs. {ComparisonShortName}";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompanySubtitle))]
    public partial string? PrimaryTaxpayerRuc { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompanySubtitle))]
    public partial int? BranchCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompanySubtitle))]
    public partial int? TaxpayerCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompanySubtitle))]
    public partial int? EmissionPointCount { get; set; }

    public string CompanySubtitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(PrimaryTaxpayerRuc) && TaxpayerCount == 1)
            {
                parts.Add($"RUC {PrimaryTaxpayerRuc}");
            }
            else if (TaxpayerCount is > 1)
            {
                parts.Add($"{TaxpayerCount.Value.ToString("N0", EcuadorCulture)} contribuyentes");
            }

            if (BranchCount is { } branches)
            {
                parts.Add(branches == 1
                    ? "1 sucursal"
                    : $"{branches.ToString("N0", EcuadorCulture)} sucursales");
            }

            if (EmissionPointCount is { } points and > 0)
            {
                parts.Add(points == 1
                    ? "1 punto de emisión"
                    : $"{points.ToString("N0", EcuadorCulture)} puntos de emisión");
            }

            return parts.Count > 0
                ? string.Join(", ", parts)
                : "Panel contable y operativo de la empresa activa";
        }
    }

    public IReadOnlyList<SalesReportItem> SalesRows => Sales?.Items.Items ?? [];
    public bool ShowEmptySales => !IsLoadingSales && Sales is { Summary.Count: 0 };

    public string SalesTotal => Sales is null
        ? "—"
        : $"USD {Sales.Summary.Total.ToString("N2", EcuadorCulture)}";

    public string SalesSubtotal => Sales is null
        ? "—"
        : $"USD {Sales.Summary.Subtotal.ToString("N2", EcuadorCulture)}";

    public string SalesTaxTotal => Sales is null
        ? "—"
        : $"USD {Sales.Summary.TaxTotal.ToString("N2", EcuadorCulture)}";

    public string SalesCount => Sales?.Summary.Count switch
    {
        null => "Consultando documentos del período…",
        0 => "Sin documentos confirmados",
        1 => "1 venta confirmada",
        var count => $"{count.Value.ToString("N0", EcuadorCulture)} ventas confirmadas",
    };

    public string RecentSalesCaption => Sales switch
    {
        null => "Consultando operaciones confirmadas del período…",
        { Summary.Count: 0 } => "No hay documentos confirmados en el rango consultado",
        { Summary.Count: var total } when SalesRows.Count < total =>
            $"Mostrando las {SalesRows.Count} más recientes de {total.ToString("N0", EcuadorCulture)} ventas del período",
        _ => $"Mostrando {SalesRows.Count} {(SalesRows.Count == 1 ? "operación confirmada" : "operaciones confirmadas")} en el período",
    };

    [RelayCommand]
    private void SwitchTenant() => ChangeTenant?.Invoke();

    [RelayCommand]
    private void OpenCompany() => OpenCompanySettings?.Invoke();

    [RelayCommand]
    private void OpenSales() => _pages.ShowDashboardSales(new SalesListFilter(_range.From, _range.To));

    [RelayCommand]
    private void OpenSaleDetail(SalesReportItem? sale)
    {
        if (sale is not null && CanReadSales && _session.TenantId == _tenantId)
        {
            _pages.ShowDashboardSaleDetail(sale.Id, _tenantId);
        }
    }

    [RelayCommand]
    private void OpenOverdue() => _pages.ShowDashboardSales(new SalesListFilter(OverdueOnly: true));

    [RelayCommand]
    private void OpenPayables() => _pages.ShowDashboardPayables();

    [RelayCommand]
    private void OpenStock() => _pages.ShowDashboardStock(LowStock?.Warehouse.Id);

    [RelayCommand]
    private void Retry()
    {
        ErrorMessage = null;
        if (CanReadSales && Sales is null)
        {
            IsLoadingSales = true;
        }

        _run?.Queue(Areas.All);
    }

    partial void OnSelectedPeriodChanged(DashboardPeriod value)
    {
        SetRange();
        Sales = null;
        SalesTrend = [];
        TopCustomers = [];
        PreviousSalesTotal = null;
        OnPropertyChanged(nameof(ComparisonName));
        OnPropertyChanged(nameof(ComparisonShortName));
        OnPropertyChanged(nameof(SalesDeltaTip));
        if (_run is not null && CanReadSales)
        {
            IsLoadingSales = true;
        }

        _run?.Queue(Areas.SalesPeriod | Areas.SalesTrend);
    }

    public void Activate()
    {
        if (_run is not null || _tenantId == Guid.Empty || _session.TenantId != _tenantId)
        {
            return;
        }

        var run = new DashboardRun();
        _run = run;
        IsConnected = false;
        if (_realtime is null)
        {
            IsOffline = true;
            ConnectionLabel = "Sin conexión";
            ConnectionTooltip = "La conexión en tiempo real no está disponible en esta sesión.";
        }
        else
        {
            IsOffline = false;
            ConnectionLabel = "Conectando…";
            ConnectionTooltip = "Estableciendo canal en tiempo real por WebSocket…";
        }

        IsInitialLoading = Sales is null && PendingItems.All(item => item.Count is null);
        IsLoadingSales = CanReadSales && Sales is null;
        run.Queue(Areas.All);
        _ = ObserveAsync(run);
    }

    public void Deactivate()
    {
        var run = _run;
        _run = null;
        IsConnected = false;
        IsOffline = false;
        IsLoadingSales = false;
        ConnectionLabel = "Sin conexión";
        ConnectionTooltip = "El canal en tiempo real está detenido mientras esta vista no está activa.";
        run?.Cancellation.Cancel();
    }

    private async Task ObserveAsync(DashboardRun run)
    {
        try
        {
            var watch = _realtime?.WatchAsync(
                _tenantId,
                area => run.Queue(ParseArea(area)),
                online => Dispatcher.UIThread.Post(() => UpdateConnection(run, online)),
                run.Token);
            try
            {
                while (await run.Signal.Reader.WaitToReadAsync(run.Token))
                {
                    run.Signal.Reader.TryRead(out _);
                    await Task.Delay(Debounce, run.Token);
                    var areas = (Areas)Interlocked.Exchange(ref run.Pending, 0);
                    if (areas != Areas.None)
                    {
                        await ReloadAsync(run, areas);
                    }
                }
            }
            finally
            {
                run.Cancellation.Cancel();
                if (watch is not null)
                {
                    await watch;
                }
            }
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested)
        {
        }
        finally
        {
            run.Cancellation.Dispose();
        }
    }

    private void UpdateConnection(DashboardRun run, bool online)
    {
        if (!IsCurrent(run))
        {
            return;
        }

        IsConnected = online;
        IsOffline = !online;
        if (online)
        {
            ConnectionLabel = string.Empty;
            ConnectionTooltip = "Conectado en tiempo real. Los cambios confirmados se reflejan automáticamente.";
            run.Queue(Areas.All);
        }
        else
        {
            ConnectionLabel = "Reconectando…";
            ConnectionTooltip = "Sin conexión en tiempo real. Reintentando conexión automáticamente.";
        }
    }

    internal async Task ReloadForTestAsync()
    {
        var run = new DashboardRun();
        _run = run;
        await ReloadAsync(run, Areas.All);
    }

    private async Task ReloadAsync(DashboardRun run, Areas areas)
    {
        if (!IsCurrent(run))
        {
            return;
        }

        SetRange();
        var range = _range;
        var salesVersion = _salesVersion;
        if (CanReadSales && areas.HasFlag(Areas.SalesPeriod) && Sales is null)
        {
            IsLoadingSales = true;
        }

        await Task.WhenAll(
            LoadAsync(
                Areas.SalesPeriod,
                CanReadSales,
                ct => _sales.GetReportAsync(range.From, range.To, 1, RecentSalesLimit, ct),
                data => Sales = data,
                () => salesVersion == _salesVersion),
            LoadAsync(
                Areas.SalesTrend,
                CanReadSales,
                ct => LoadSalesTrendAsync(range, ct),
                data => ApplySalesTrend(data, range),
                () => salesVersion == _salesVersion),
            LoadAsync(
                Areas.Receivables,
                CanReadOverdue,
                ct => _sales.ListSalesAsync(1, PendingSampleSize, null, null, null, new SalesListFilter(OverdueOnly: true), ct),
                data =>
                {
                    _overdue!.Count = data.TotalCount;
                    _overdue.Context = data.TotalCount switch
                    {
                        0 => "Sin cobros vencidos a la fecha",
                        var total when data.Items.Count == total =>
                            $"Crédito vencido por cobrar, USD {data.Items.Sum(item => item.Total).ToString("N2", EcuadorCulture)}",
                        _ => "Ventas a crédito con plazo vencido",
                    };
                }),
            LoadAsync(
                Areas.Inventory,
                CanReadStock,
                ct => _inventory.GetStockAsync(null, 1, 1, null, belowMinimum: true, ct: ct),
                data =>
                {
                    LowStock = data;
                    _stock!.Count = data.Items.TotalCount;
                    _stock.Context = data.Items.TotalCount switch
                    {
                        0 => $"Stock cubierto en {data.Warehouse.Name}",
                        1 => $"1 artículo por reponer en {data.Warehouse.Name}",
                        var count => $"{count.ToString("N0", EcuadorCulture)} artículos por reponer en {data.Warehouse.Name}",
                    };
                }),
            LoadAsync(
                Areas.Purchases,
                CanReadPayables,
                ct => _purchases.ListPayableDocumentsAsync(1, PendingSampleSize, null, ct),
                data =>
                {
                    _payables!.Count = data.TotalCount;
                    _payables.Context = data.TotalCount switch
                    {
                        0 => "Sin obligaciones pendientes con proveedores",
                        var total when data.Items.Count == total =>
                            $"Saldo pendiente de USD {data.Items.Sum(item => item.Balance).ToString("N2", EcuadorCulture)}",
                        _ => "Compras confirmadas con saldo por pagar",
                    };
                }),
            LoadAsync(
                Areas.Branches,
                CanReadBranches,
                _api.GetBranchesAsync,
                data => BranchCount = data.Count),
            LoadAsync(
                Areas.Taxpayers,
                CanReadTaxpayers,
                _api.GetTaxpayersAsync,
                data =>
                {
                    TaxpayerCount = data.Count;
                    PrimaryTaxpayerRuc = data.Count > 0 ? data[0].Ruc : null;
                    EmissionPointCount = data.Sum(taxpayer => taxpayer.Establishments.Sum(site => site.EmissionPoints.Count));
                }));

        if (IsCurrent(run))
        {
            if (areas.HasFlag(Areas.SalesPeriod) && salesVersion == _salesVersion)
            {
                IsLoadingSales = false;
            }

            ResortPendingItems();
            UpdatePendingSummary();
            IsInitialLoading = false;
            ErrorMessage = _errors.Count == 0 ? null : string.Join(Environment.NewLine, _errors.Values.Distinct());
        }

        async Task LoadAsync<T>(
            Areas part,
            bool allowed,
            Func<CancellationToken, Task<T>> fetch,
            Action<T> apply,
            Func<bool>? isLatest = null)
        {
            if (!allowed || !areas.HasFlag(part))
            {
                return;
            }

            try
            {
                var data = await fetch(run.Token);
                if (IsCurrent(run) && (isLatest?.Invoke() ?? true))
                {
                    _errors.Remove(part);
                    apply(data);
                }
            }
            catch (ApiException ex)
            {
                if (IsCurrent(run) && (isLatest?.Invoke() ?? true))
                {
                    _errors[part] = ex.Message;
                }
            }
            catch (HttpRequestException)
            {
                if (IsCurrent(run) && (isLatest?.Invoke() ?? true))
                {
                    _errors[part] = "No se pudo conectar con el servidor de Orvix.";
                }
            }
            catch (OperationCanceledException) when (!run.Token.IsCancellationRequested)
            {
                if (IsCurrent(run) && (isLatest?.Invoke() ?? true))
                {
                    _errors[part] = "La API tardó demasiado en responder.";
                }
            }
        }
    }

    private async Task<DashboardSalesTrend> LoadSalesTrendAsync((DateOnly From, DateOnly To) range, CancellationToken ct)
    {
        var items = new List<SalesReportItem>();
        for (var page = 1; page <= TrendMaxPages; page++)
        {
            var report = await _sales.GetReportAsync(range.From, range.To, page, TrendPageSize, ct);
            items.AddRange(report.Items.Items);
            if (report.Items.Items.Count == 0 || items.Count >= report.Items.TotalCount)
            {
                break;
            }
        }

        var previous = ComparisonRange(range);
        var summary = await _sales.GetReportAsync(previous.From, previous.To, 1, 1, ct);
        return new DashboardSalesTrend(items, summary.Summary.Total, summary.Summary.Count);
    }

    private (DateOnly From, DateOnly To) ComparisonRange((DateOnly From, DateOnly To) range) => SelectedPeriod switch
    {
        { Rolling: true } => (range.From.AddDays(-30), range.From.AddDays(-1)),
        { MonthOffset: < 0 } => (range.From.AddMonths(-1), range.From.AddDays(-1)),
        _ => (range.From.AddMonths(-1), range.To.AddMonths(-1)),
    };

    private void ApplySalesTrend(DashboardSalesTrend data, (DateOnly From, DateOnly To) range)
    {
        var byDay = data.Items
            .GroupBy(item => item.SaleDate)
            .ToDictionary(group => group.Key, group => (Total: group.Sum(item => item.Total), Count: group.Count()));
        var points = new List<ChartPoint>();
        for (var day = range.From; day <= range.To; day = day.AddDays(1))
        {
            var (total, count) = byDay.GetValueOrDefault(day);
            var sales = count == 1 ? "1 venta" : $"{count.ToString("N0", EcuadorCulture)} ventas";
            points.Add(new ChartPoint(
                day.ToString("dd/MM", EcuadorCulture),
                (double)total,
                $"USD {total.ToString("N2", EcuadorCulture)}, {sales}",
                day.ToString("ddd dd/MM", EcuadorCulture)));
        }

        SalesTrend = points;
        PreviousSalesTotal = data.PreviousTotal;

        var grandTotal = data.Items.Sum(item => item.Total);
        var ranking = data.Items
            .GroupBy(item => item.CustomerName)
            .Select(group => (Name: group.Key, Total: group.Sum(item => item.Total)))
            .OrderByDescending(entry => entry.Total)
            .Take(TopCustomerLimit)
            .ToList();
        var top = ranking.Count == 0 ? 0m : ranking[0].Total;
        TopCustomers = [.. ranking.Select((entry, index) => new DashboardCustomerShare(
            index + 1,
            entry.Name,
            entry.Total,
            top == 0m ? 0 : (double)(entry.Total / top),
            grandTotal == 0m ? 0 : (double)(entry.Total / grandTotal * 100m)))];
    }

    private void ResortPendingItems()
    {
        if (PendingItems.Count <= 1)
        {
            return;
        }

        PendingItems =
        [
            .. PendingItems
                .OrderByDescending(item => item.RequiresAttention)
                .ThenBy(item => item.IsClear ? 1 : 0)
                .ThenBy(item => item.Priority),
        ];
    }

    private void UpdatePendingSummary()
    {
        var attentionItems = PendingItems.Where(item => item.RequiresAttention).ToList();
        if (attentionItems.Count > 0)
        {
            var total = attentionItems.Sum(item => item.Count ?? 0);
            PendingAttentionCount = total;
            HasAttentionPending = true;
            AllPendingClear = false;
            PendingSummaryLabel = total == 1
                ? "1 pendiente activo"
                : $"{total.ToString("N0", EcuadorCulture)} pendientes activos";
        }
        else if (PendingItems.Count > 0 && PendingItems.All(item => item.IsClear))
        {
            PendingAttentionCount = 0;
            HasAttentionPending = false;
            AllPendingClear = true;
            PendingSummaryLabel = "Todo al día";
        }
        else
        {
            HasAttentionPending = false;
            AllPendingClear = false;
            PendingSummaryLabel = "Corte actual";
        }
    }

    private void SetRange()
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Ecuador).DateTime);
        var start = new DateOnly(today.Year, today.Month, 1).AddMonths(SelectedPeriod.MonthOffset);
        var range = SelectedPeriod.Rolling
            ? (today.AddDays(-29), today)
            : (start, SelectedPeriod.MonthOffset < 0 ? start.AddMonths(1).AddDays(-1) : today);
        if (range == _range)
        {
            return;
        }

        _range = range;
        _salesVersion++;
        PeriodLabel = $"{range.Item1:dd/MM/yyyy} al {range.Item2:dd/MM/yyyy}";
    }

    private bool IsCurrent(DashboardRun run) =>
        ReferenceEquals(run, _run)
        && !run.Token.IsCancellationRequested
        && _session.TenantId == _tenantId;

    private static Areas ParseArea(string area) => area switch
    {
        "sales" => Areas.SalesPeriod | Areas.SalesTrend | Areas.Receivables,
        "inventory" => Areas.Inventory,
        "purchases" => Areas.Purchases,
        "platform" => Areas.Branches | Areas.Taxpayers,
        _ => Areas.None,
    };

    [Flags]
    private enum Areas
    {
        None = 0,
        SalesPeriod = 1,
        Receivables = 2,
        Inventory = 4,
        Purchases = 8,
        Branches = 16,
        Taxpayers = 32,
        SalesTrend = 64,
        All = SalesPeriod | Receivables | Inventory | Purchases | Branches | Taxpayers | SalesTrend,
    }

    private sealed class DashboardRun
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public CancellationToken Token => Cancellation.Token;
        public Channel<bool> Signal { get; } = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
        });
        public int Pending;

        public void Queue(Areas areas)
        {
            if (areas != Areas.None)
            {
                Interlocked.Or(ref Pending, (int)areas);
                Signal.Writer.TryWrite(true);
            }
        }
    }
}
