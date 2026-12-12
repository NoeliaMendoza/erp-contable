using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

public sealed record BudgetMonthChoice(int Value, string Label);
public sealed record BudgetCenterFilter(Guid? Id, string Display, bool WithoutCenter = false);

public sealed partial class BudgetsViewModel : ViewModelBase
{
    private readonly BudgetApi _api;
    public BudgetsViewModel(BudgetApi api, SessionState session, TimeProvider? time = null)
    {
        _api = api;
        CanWrite = session.Can("accounting.budgets.write");
        var today = AccountingClock.EcuadorToday(time ?? TimeProvider.System);
        Year = today.Year;
        FormMonth = Months.First(m => m.Value == today.Month);
        FilterMonth = AllMonths[0];
        FormCenter = new CostCenterChoice(null, "Sin centro");
        FilterCenter = new BudgetCenterFilter(null, "Todos los centros");
        _ = InitializeCommand.ExecuteAsync(null);
    }

    public bool CanWrite { get; }
    public IReadOnlyList<BudgetMonthChoice> Months { get; } = Enumerable.Range(1, 12)
        .Select(m => new BudgetMonthChoice(m, CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(m))).ToList();
    public IReadOnlyList<BudgetMonthChoice> AllMonths => new[] { new BudgetMonthChoice(0, "Todo el año") }.Concat(Months).ToList();
    public ObservableCollection<BudgetAccountItem> Accounts { get; } = [];
    public ObservableCollection<CostCenterChoice> Centers { get; } = [];
    public ObservableCollection<BudgetCenterFilter> CenterFilters { get; } = [];
    public ObservableCollection<BudgetExecutionRow> Lines { get; } = [];
    public ObservableCollection<BudgetMonthItem> MonthlyTotals { get; } = [];
    [ObservableProperty] public partial int Year { get; set; }
    [ObservableProperty] public partial string YearText { get; set; } = string.Empty;
    partial void OnYearChanged(int value) => YearText = value.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] public partial BudgetMonthChoice? FilterMonth { get; set; }
    [ObservableProperty] public partial BudgetAccountItem? FilterAccount { get; set; }
    [ObservableProperty] public partial BudgetCenterFilter? FilterCenter { get; set; }
    [ObservableProperty] public partial BudgetAccountItem? FormAccount { get; set; }
    [ObservableProperty] public partial BudgetMonthChoice? FormMonth { get; set; }
    [ObservableProperty] public partial CostCenterChoice? FormCenter { get; set; }
    [ObservableProperty] public partial string AmountText { get; set; } = string.Empty;
    [ObservableProperty] public partial string? FormError { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    [ObservableProperty] public partial BudgetReportItem? Report { get; set; }
    [ObservableProperty] public partial string RangeLabel { get; set; } = string.Empty;
    [ObservableProperty] public partial string ReconciliationLabel { get; set; } = string.Empty;
    public bool HasReport => Report is not null;
    public ClientPager<BudgetExecutionRow> LinesPage => _linesPage ??= new(Lines, 25);
    private ClientPager<BudgetExecutionRow>? _linesPage;
    [ObservableProperty] public partial bool IsReconciled { get; set; }

    /// <summary>El error del año se muestra junto al filtro; el resto, en el formulario.</summary>
    public string? YearError => FormError is { } error && error.StartsWith("Indique un año", StringComparison.Ordinal) ? error : null;
    public string? AmountError => FormError is { } error && YearError is null ? error : null;
    partial void OnFormErrorChanged(string? value)
    {
        OnPropertyChanged(nameof(YearError));
        OnPropertyChanged(nameof(AmountError));
    }
    public bool IsEmpty => Report is not null && Lines.Count == 0 && !IsBusy && ErrorMessage is null;

    [RelayCommand]
    private async Task InitializeAsync()
    {
        if (IsBusy) { return; }
        var loading = _api.OptionsAsync();
        await RunAsync(async () =>
        {
            var options = await loading;
            var selectedAccountId = FormAccount?.Id;
            var selectedCenter = FormCenter;
            Accounts.Clear();
            foreach (var account in options.Accounts) { Accounts.Add(account); }
            FormAccount = Accounts.FirstOrDefault(a => a.Id == selectedAccountId);
            Centers.Clear();
            var unassigned = new CostCenterChoice(null, "Sin centro");
            Centers.Add(unassigned);
            foreach (var center in options.Centers) { Centers.Add(new CostCenterChoice(center.Id, center.Display)); }
            FormCenter = selectedCenter is null ? null : Centers.FirstOrDefault(c => c.Id == selectedCenter.Id);
        });
        if (loading.IsCompletedSuccessfully) { await LoadAsync(); }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) { return; }
        if (!TryApplyYear()) { return; }

        FormError = null;
        await RunAsync(async () =>
        {
            var report = await _api.ReportAsync(Year, FilterMonth is { Value: > 0 } month ? month.Value : null,
                FilterAccount?.Id, FilterCenter?.Id, FilterCenter?.WithoutCenter ?? false);
            Report = report;
            Lines.Clear();
            foreach (var line in report.Lines) { Lines.Add(line); }
            MonthlyTotals.Clear();
            foreach (var item in report.Months) { MonthlyTotals.Add(item); }
            RebuildCenterFilters(report);
            RangeLabel = report.Month is { } m
                ? $"{CultureInfo.CurrentCulture.TextInfo.ToTitleCase(CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(m))} de {report.Year}"
                : $"Año {report.Year} completo";
            var r = report.Reconciliation;
            IsReconciled = r.IsReconciled;
            ReconciliationLabel = (r.IsReconciled ? "Cuadre correcto. " : "Diferencia detectada. ")
                + $"Real global: ingresos {r.AllCenters.IncomeActual:N2}, gastos {r.AllCenters.ExpenseActual:N2}. "
                + $"Con centro: ingresos {r.Assigned.IncomeActual:N2}, gastos {r.Assigned.ExpenseActual:N2}. "
                + $"Sin centro: ingresos {r.WithoutCenter.IncomeActual:N2}, gastos {r.WithoutCenter.ExpenseActual:N2}.";
        });
        OnPropertyChanged(nameof(HasReport));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void RebuildCenterFilters(BudgetReportItem report)
    {
        var selected = FilterCenter;
        var choices = Centers.Where(c => c.Id.HasValue).Select(c => new BudgetCenterFilter(c.Id, c.Display))
            .Concat(report.Lines.Where(l => l.CostCenterId.HasValue).Select(l => new BudgetCenterFilter(l.CostCenterId, l.CenterLabel)))
            .DistinctBy(c => c.Id).ToList();
        if (selected is { Id: not null } && choices.All(c => c.Id != selected.Id)) { choices.Add(selected); }
        CenterFilters.Clear();
        CenterFilters.Add(new BudgetCenterFilter(null, "Todos los centros"));
        CenterFilters.Add(new BudgetCenterFilter(null, "Sin centro", true));
        foreach (var choice in choices) { CenterFilters.Add(choice); }
        FilterCenter = CenterFilters.FirstOrDefault(c => c.Id == selected?.Id && c.WithoutCenter == (selected?.WithoutCenter ?? false))
            ?? CenterFilters[0];
    }

    [RelayCommand]
    private void Edit(BudgetExecutionRow? row)
    {
        if (!CanWrite || IsBusy || row is null || Report is null) { return; }
        Year = Report.Year;
        YearText = Report.Year.ToString(CultureInfo.InvariantCulture);
        FormAccount = Accounts.FirstOrDefault(a => a.Id == row.AccountId);
        FormCenter = Centers.FirstOrDefault(c => c.Id == row.CostCenterId);
        FormMonth = Months.First(m => m.Value == row.Month);
        AmountText = row.Budget.ToString("0.00", CultureInfo.CurrentCulture);
        FormError = FormAccount is null || FormCenter is null ? "La cuenta o el centro está inactivo; se conserva el histórico pero no admite nuevos presupuestos." : null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanWrite || IsBusy) { return; }
        SuccessMessage = null;
        if (!TryApplyYear()) { return; }
        var text = (AmountText ?? string.Empty).Trim();
        var negative = text.StartsWith('-');
        if (FormAccount is null || FormMonth is null || FormCenter is null || string.IsNullOrEmpty(text) || text == "-"
            || !ManualJournalLineDraft.TryParseAmount(negative ? text[1..] : text, out var amount))
        {
            FormError = "Seleccione cuenta, mes y centro e indique un importe sin separadores de miles, con hasta dos decimales.";
            return;
        }

        FormError = null;
        var saving = _api.SaveBudgetAsync(new SaveBudgetPayload(Year, FormMonth.Value, FormAccount.Id, FormCenter.Id, negative ? -amount : amount));
        await RunAsync(() => saving);
        if (saving.IsCompletedSuccessfully) { SuccessMessage = "Presupuesto mensual guardado."; await LoadAsync(); }
    }

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        FilterAccount = null; FilterCenter = CenterFilters.FirstOrDefault(); FilterMonth = AllMonths[0];
        return LoadAsync();
    }

    private bool TryApplyYear()
    {
        if (!int.TryParse(YearText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year is < 2000 or > 2100)
        {
            FormError = "Indique un año entre 2000 y 2100.";
            return false;
        }

        Year = year;
        YearText = year.ToString(CultureInfo.InvariantCulture);
        return true;
    }
}
