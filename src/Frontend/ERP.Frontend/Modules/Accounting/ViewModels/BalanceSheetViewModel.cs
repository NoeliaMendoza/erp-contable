using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

/// <summary>
/// Estado de situación financiera a una fecha de corte (#55), calculado a partir del balance de
/// comprobación. Separa patrimonio registrado, resultados acumulados anteriores no cerrados y
/// resultado del ejercicio corriente sin duplicarlos, verificando <c>Activo = Pasivo + Patrimonio</c>.
/// </summary>
public sealed partial class BalanceSheetViewModel : ViewModelBase
{
    private readonly FinancialStatementsApi _api;
    private readonly Action<Guid, DateOnly, DateOnly>? _openLedger;
    private readonly Action<DateOnly, DateOnly>? _openIncomeStatement;
    private readonly TimeProvider _time;

    public BalanceSheetViewModel(
        FinancialStatementsApi api,
        Action<Guid, DateOnly, DateOnly>? openLedger = null,
        Action<DateOnly, DateOnly>? openIncomeStatement = null,
        TimeProvider? time = null)
    {
        _api = api;
        _openLedger = openLedger;
        _openIncomeStatement = openIncomeStatement;
        _time = time ?? TimeProvider.System;
        ResetDefaultDate();
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanOpenLedger => _openLedger is not null;

    public bool CanOpenIncomeStatement => _openIncomeStatement is not null;

    public ObservableCollection<FinancialStatementLineItem> AssetLines { get; } = [];

    public ObservableCollection<FinancialStatementLineItem> LiabilityLines { get; } = [];

    public ObservableCollection<FinancialStatementLineItem> EquityLines { get; } = [];

    [ObservableProperty]
    public partial DateTime? AsOfDate { get; set; }

    [ObservableProperty]
    public partial string? FilterError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial BalanceSheetItem? Statement { get; set; }

    [ObservableProperty]
    public partial string CutOffLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EquationLabel { get; set; } = string.Empty;

    public bool HasReport => Statement is not null;

    public bool IsEmpty => HasReport
        && AssetLines.Count == 0
        && LiabilityLines.Count == 0
        && EquityLines.Count == 0
        && Statement?.PriorPeriodsNetResult == 0m
        && Statement?.CurrentPeriodNetResult == 0m
        && !IsBusy
        && ErrorMessage is null;

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (AsOfDate is not { } asOfDt)
        {
            FilterError = "Indique la fecha de corte.";
            return;
        }

        FilterError = null;
        var asOf = DateOnly.FromDateTime(asOfDt);
        await RunAsync(async () =>
        {
            var result = await _api.GetBalanceSheetAsync(asOf);
            Statement = result;

            AssetLines.Clear();
            foreach (var line in result.AssetLines)
            {
                AssetLines.Add(line);
            }

            LiabilityLines.Clear();
            foreach (var line in result.LiabilityLines)
            {
                LiabilityLines.Add(line);
            }

            EquityLines.Clear();
            foreach (var line in result.EquityLines)
            {
                EquityLines.Add(line);
            }

            CutOffLabel = $"Al {result.AsOfDate.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)}";
            EquationLabel = result.IsBalanced
                ? $"Ecuación contable cuadrada: Activo {result.TotalAssetsLabel} = Pasivo + Patrimonio {result.TotalLiabilitiesAndEquityLabel}"
                : $"Diferencia detectada: Activo {result.TotalAssetsLabel} vs Pasivo + Patrimonio {result.TotalLiabilitiesAndEquityLabel} ({result.DifferenceLabel})";
        });

        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        ResetDefaultDate();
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

        var yearStart = new DateOnly(current.AsOfDate.Year, 1, 1);
        _openLedger(line.AccountId, yearStart, current.AsOfDate);
    }

    [RelayCommand]
    private void OpenCurrentIncomeStatement()
    {
        if (Statement is not { } current || _openIncomeStatement is null)
        {
            return;
        }

        _openIncomeStatement(new DateOnly(current.AsOfDate.Year, 1, 1), current.AsOfDate);
    }

    private void ResetDefaultDate()
    {
        var today = AccountingClock.EcuadorToday(_time);
        AsOfDate = new DateTime(today.Year, today.Month, today.Day);
    }
}
