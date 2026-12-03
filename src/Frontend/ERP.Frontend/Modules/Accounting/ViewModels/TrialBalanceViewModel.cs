using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

/// <summary>
/// Balance de comprobación por rango inclusivo de fechas contables y filtro opcional por cuenta (#36).
/// Muestra saldo inicial (antes de Desde), movimientos del intervalo ([Desde, Hasta]),
/// saldo final acumulado (hasta Hasta), totales de columnas y conciliación con el libro diario.
/// </summary>
public sealed partial class TrialBalanceViewModel : ViewModelBase
{
    private readonly TrialBalanceApi _api;
    private readonly TimeProvider _time;
    private readonly Action<Guid, DateOnly, DateOnly>? _openLedger;
    private (DateOnly From, DateOnly To)? _appliedRange;

    public TrialBalanceViewModel(
        TrialBalanceApi api,
        TimeProvider? time = null,
        Action<Guid, DateOnly, DateOnly>? openLedger = null)
    {
        _api = api;
        _time = time ?? TimeProvider.System;
        _openLedger = openLedger;
        ResetDefaultDates();
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanOpenLedger => _openLedger is not null;

    public ObservableCollection<TrialBalanceLineItem> Lines { get; } = [];

    [ObservableProperty]
    public partial DateTime? From { get; set; }

    [ObservableProperty]
    public partial DateTime? To { get; set; }

    [ObservableProperty]
    public partial string? AccountFilter { get; set; }

    [ObservableProperty]
    public partial bool IncludeZeroAccounts { get; set; }

    [ObservableProperty]
    public partial string? FilterError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial TrialBalanceTotalsItem? Totals { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial TrialBalanceReconciliationItem? Reconciliation { get; set; }

    [ObservableProperty]
    public partial string ReconciliationLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RangeSummaryLabel { get; set; } = string.Empty;

    public bool HasReport => Totals is not null && Reconciliation is not null;

    public bool HasLines => Lines.Count > 0;

    public bool IsEmpty => Lines.Count == 0 && !IsBusy && ErrorMessage is null;

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (From is not { } startDt || To is not { } endDt)
        {
            FilterError = "Indique tanto la fecha inicial como la final.";
            return;
        }

        var from = DateOnly.FromDateTime(startDt);
        var to = DateOnly.FromDateTime(endDt);
        if (from > to)
        {
            FilterError = "La fecha inicial no puede ser posterior a la final.";
            return;
        }

        FilterError = null;
        await RunAsync(async () =>
        {
            var report = await _api.GetAsync(from, to, AccountFilter, IncludeZeroAccounts);
            Lines.Clear();
            foreach (var line in report.Items)
            {
                Lines.Add(line);
            }

            Totals = report.Totals;
            Reconciliation = report.Reconciliation;
            _appliedRange = (report.From, report.To);
            RangeSummaryLabel = $"Intervalo inclusivo: {report.From.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)} al {report.To.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)} · {report.Items.Count} cuenta(s)";
            ReconciliationLabel = FormatReconciliation(report);
        });

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(HasLines));
    }

    [RelayCommand]
    private Task FilterAsync() => LoadAsync();

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        ResetDefaultDates();
        AccountFilter = null;
        IncludeZeroAccounts = false;
        FilterError = null;
        return LoadAsync();
    }

    [RelayCommand]
    private void OpenLedger(TrialBalanceLineItem? line)
    {
        if (line is null || _openLedger is null || _appliedRange is not { } range)
        {
            return;
        }

        _openLedger(line.AccountId, range.From, range.To);
    }

    private void ResetDefaultDates()
    {
        var today = AccountingClock.EcuadorToday(_time);
        From = new DateTime(today.Year, today.Month, 1);
        To = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
    }

    private static string FormatReconciliation(TrialBalanceItem report)
    {
        var r = report.Reconciliation;
        var state = r.IsBalanced ? "Libro diario cuadrado" : "Diferencia detectada en el libro diario";
        return $"{state}: {r.TotalEntriesUpToToCount} asiento(s) contabilizados hasta el cierre "
            + $"({r.EntriesBeforeFromCount} anteriores a la fecha inicial y {r.EntriesInPeriodCount} en el intervalo).";
    }
}
