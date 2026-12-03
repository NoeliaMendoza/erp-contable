using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

/// <summary>
/// Estado de resultados por rango inclusivo de fechas (#55), calculado a partir del balance de
/// comprobación clasificándolas por <c>AccountKind</c> (<c>Income</c> menos <c>Expense</c>).
/// Permite navegar desde cada partida al libro mayor de la cuenta.
/// </summary>
public sealed partial class IncomeStatementViewModel : ViewModelBase
{
    private readonly FinancialStatementsApi _api;
    private readonly Action<Guid, DateOnly, DateOnly>? _openLedger;
    private readonly Action? _goBack;
    private readonly TimeProvider _time;

    public IncomeStatementViewModel(
        FinancialStatementsApi api,
        Action<Guid, DateOnly, DateOnly>? openLedger = null,
        DateOnly? initialFrom = null,
        DateOnly? initialTo = null,
        Action? goBack = null,
        TimeProvider? time = null)
    {
        _api = api;
        _openLedger = openLedger;
        _goBack = goBack;
        _time = time ?? TimeProvider.System;

        if (initialFrom is { } from && initialTo is { } to)
        {
            From = new DateTime(from.Year, from.Month, from.Day);
            To = new DateTime(to.Year, to.Month, to.Day);
        }
        else
        {
            ResetDefaultDates();
        }

        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanOpenLedger => _openLedger is not null;

    public bool CanGoBack => _goBack is not null;

    public ObservableCollection<FinancialStatementLineItem> IncomeLines { get; } = [];

    public ObservableCollection<FinancialStatementLineItem> ExpenseLines { get; } = [];

    [ObservableProperty]
    public partial DateTime? From { get; set; }

    [ObservableProperty]
    public partial DateTime? To { get; set; }

    [ObservableProperty]
    public partial string? FilterError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial IncomeStatementItem? Statement { get; set; }

    [ObservableProperty]
    public partial string RangeSummaryLabel { get; set; } = string.Empty;

    public bool HasReport => Statement is not null;

    public bool IsEmpty => HasReport && IncomeLines.Count == 0 && ExpenseLines.Count == 0 && !IsBusy && ErrorMessage is null;

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (From is not { } fromDt || To is not { } toDt)
        {
            FilterError = "Indique tanto la fecha inicial como la final.";
            return;
        }

        var from = DateOnly.FromDateTime(fromDt);
        var to = DateOnly.FromDateTime(toDt);
        if (from > to)
        {
            FilterError = "La fecha inicial no puede ser posterior a la final.";
            return;
        }

        FilterError = null;
        await RunAsync(async () =>
        {
            var result = await _api.GetIncomeStatementAsync(from, to);
            Statement = result;
            IncomeLines.Clear();
            foreach (var line in result.IncomeLines)
            {
                IncomeLines.Add(line);
            }

            ExpenseLines.Clear();
            foreach (var line in result.ExpenseLines)
            {
                ExpenseLines.Add(line);
            }

            RangeSummaryLabel = $"Del {result.From.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)} al {result.To.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)}";
        });

        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private Task FilterAsync() => LoadAsync();

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        ResetDefaultDates();
        FilterError = null;
        return LoadAsync();
    }

    [RelayCommand]
    private void OpenLedger(FinancialStatementLineItem? line)
    {
        if (line is null || Statement is not { } current || _openLedger is null)
        {
            return;
        }

        _openLedger(line.AccountId, current.From, current.To);
    }

    [RelayCommand]
    private void GoBack() => _goBack?.Invoke();

    private void ResetDefaultDates()
    {
        var (from, to) = AccountingClock.EcuadorCurrentMonth(_time);
        From = new DateTime(from.Year, from.Month, from.Day);
        To = new DateTime(to.Year, to.Month, to.Day);
    }
}
