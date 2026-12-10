using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Reporting;
using ERP.Frontend.Shared.Api;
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
    private readonly AccountingApi? _chartApi;
    private IReadOnlyDictionary<Guid, AccountItem>? _chart;

    public BalanceSheetViewModel(
        FinancialStatementsApi api,
        Action<Guid, DateOnly, DateOnly>? openLedger = null,
        Action<DateOnly, DateOnly>? openIncomeStatement = null,
        TimeProvider? time = null,
        string? companyName = null,
        AccountingApi? chartApi = null)
    {
        _chartApi = chartApi;
        _api = api;
        CompanyName = companyName ?? string.Empty;
        _openLedger = openLedger;
        _openIncomeStatement = openIncomeStatement;
        _time = time ?? TimeProvider.System;
        ResetDefaultDate();
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanOpenLedger => _openLedger is not null;

    public string CompanyName { get; }

    public bool HasCompanyName => CompanyName.Length > 0;

    public bool HasPriorResults => Statement is { PriorPeriodsNetResult: not 0m };

    public string CurrentResultTitle => BalanceSheetText.CurrentResult(Statement?.CurrentPeriodNetResult ?? 0m);

    public string PriorResultsTitle => BalanceSheetText.PriorResults;

    public bool IsBalanced => Statement?.IsBalanced ?? false;

    /// <summary>Hoja de Excel del balance general consultado.</summary>
    public ReportingExportFile? CreateExcelExport() =>
        Statement is null ? null : AccountingBookExports.BalanceSheet(CompanyName, Statement, Rows, HasGroups);

    /// <summary>
    /// Plan de cuentas para agrupar el balance. Si no se puede leer, el balance se muestra sin grupos:
    /// los saldos siguen siendo correctos, solo cambia la presentación.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, AccountItem>?> LoadChartAsync()
    {
        if (_chartApi is null)
        {
            return null;
        }

        try
        {
            var accounts = new Dictionary<Guid, AccountItem>();
            PagedResult<AccountItem> page;
            var number = 1;
            do
            {
                page = await _chartApi.ListAsync(number++, 100, null, null);
                foreach (var account in page.Items)
                {
                    accounts[account.Id] = account;
                }
            }
            while (page.Items.Count > 0 && number <= page.TotalPages);

            return accounts;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    public bool CanOpenIncomeStatement => _openIncomeStatement is not null;

    public ObservableCollection<FinancialStatementLineItem> AssetLines { get; } = [];

    /// <summary>Filas del balance tal como se imprime, con los grupos del plan de cuentas.</summary>
    public ObservableCollection<BalanceSheetRow> Rows { get; } = [];

    /// <summary>Hay grupos del plan (corriente, no corriente…): se muestra la columna de subtotales.</summary>
    [ObservableProperty]
    public partial bool HasGroups { get; set; }

    public ObservableCollection<FinancialStatementLineItem> LiabilityLines { get; } = [];

    public ObservableCollection<FinancialStatementLineItem> EquityLines { get; } = [];

    [ObservableProperty]
    public partial DateTime? AsOfDate { get; set; }

    [ObservableProperty]
    public partial string? FilterError { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    [NotifyPropertyChangedFor(nameof(HasPriorResults))]
    [NotifyPropertyChangedFor(nameof(CurrentResultTitle))]
    [NotifyPropertyChangedFor(nameof(IsBalanced))]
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
            _chart ??= await LoadChartAsync();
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

            Rows.Clear();
            foreach (var row in BalanceSheetLayout.Build(result, _chart))
            {
                Rows.Add(row);
            }

            HasGroups = BalanceSheetLayout.HasGroups(Rows);
            CutOffLabel = AccountingBookExports.CutOffText(result.AsOfDate);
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
