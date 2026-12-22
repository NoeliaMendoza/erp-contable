using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Payroll.ViewModels;

public sealed partial class PayrollViewModel : ViewModelBase
{
    private readonly PayrollApi _api;
    private readonly SessionState _session;
    public PayrollViewModel(PayrollApi api, SessionState session)
    {
        _api = api;
        _session = session;
        CanReadEmployees = session.Can("payroll.employees.read");
        CanWriteEmployees = session.Can("payroll.employees.write");
        CanReadRuns = session.Can("payroll.runs.read");
        CanReadNovelties = session.Can("payroll.novelties.read");
        CanReadConcepts = session.Can("payroll.concepts.read");
        CanWriteNovelty = session.Can("payroll.novelties.write");
        CanReadObligations = session.Can("payroll.obligations.read");
        CanGenerate = session.Can("payroll.runs.generate");
        CanPost = session.Can("payroll.runs.post");
        Period = DateTimeOffset.Now;
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanReadEmployees { get; }
    public bool CanWriteEmployees { get; }
    public bool CanManageEmployees => CanReadEmployees && CanWriteEmployees;
    public bool CanReadRuns { get; }
    public bool CanReadNovelties { get; }
    public bool CanReadConcepts { get; }
    public bool CanWriteNovelty { get; }
    public bool CanRegisterNovelty => CanWriteNovelty && CanReadEmployees && CanReadConcepts;
    public bool CanReadObligations { get; }
    public bool CanGenerate { get; }
    public bool CanPost { get; }
    public ObservableCollection<PayrollEmployee> Employees { get; } = [];
    public ObservableCollection<PayrollNovelty> Novelties { get; } = [];
    public ObservableCollection<PayrollConcept> Concepts { get; } = [];
    public ObservableCollection<PayrollRun> Runs { get; } = [];
    public ObservableCollection<PayrollObligation> Obligations { get; } = [];
    [ObservableProperty] public partial DateTimeOffset Period { get; set; }
    [ObservableProperty] public partial PayrollRun? SelectedRun { get; set; }
    [ObservableProperty] public partial bool ConfirmGenerate { get; set; }
    [ObservableProperty] public partial bool ConfirmPost { get; set; }
    [ObservableProperty] public partial bool ConfirmNovelty { get; set; }
    [ObservableProperty] public partial PayrollEmployee? SelectedEmployee { get; set; }
    [ObservableProperty] public partial PayrollConcept? SelectedConcept { get; set; }
    [ObservableProperty] public partial decimal NoveltyQuantity { get; set; } = 1;
    [ObservableProperty] public partial decimal? NoveltyAmount { get; set; }
    [ObservableProperty] public partial string? SupportReference { get; set; }
    [ObservableProperty] public partial string EmployeeIdentification { get; set; } = string.Empty;
    [ObservableProperty] public partial string EmployeeFullName { get; set; } = string.Empty;
    [ObservableProperty] public partial string EmployeePosition { get; set; } = string.Empty;
    [ObservableProperty] public partial DateTimeOffset? EmployeeHireDate { get; set; } = DateTimeOffset.Now;
    [ObservableProperty] public partial decimal EmployeeMonthlySalary { get; set; }
    [ObservableProperty] public partial string? SuccessMessage { get; set; }
    public bool IsEmpty => Employees.Count + Novelties.Count + Runs.Count + Obligations.Count == 0 && !IsBusy;
    public bool IsEmployeeListEmpty => Employees.Count == 0;
    public bool IsNoveltyListEmpty => Novelties.Count == 0;
    public bool IsObligationListEmpty => Obligations.Count == 0;
    public bool CanPostSelected => CanPost && SelectedRun?.Status == "Draft";
    partial void OnSelectedRunChanged(PayrollRun? value) => OnPropertyChanged(nameof(CanPostSelected));
    [RelayCommand] private void SelectRun(PayrollRun? run) => SelectedRun = run;

    [RelayCommand]
    private async Task CreateEmployeeAsync()
    {
        if (!CanManageEmployees || IsBusy)
        {
            return;
        }

        var identification = EmployeeIdentification.Trim();
        var fullName = EmployeeFullName.Trim();
        var position = EmployeePosition.Trim();
        if (identification.Length is not 10 || !identification.All(char.IsAsciiDigit))
        {
            ErrorMessage = "Ingrese una cédula ecuatoriana de 10 dígitos.";
            return;
        }
        if (fullName.Length == 0 || position.Length == 0 || EmployeeHireDate is null || EmployeeMonthlySalary <= 0m)
        {
            ErrorMessage = "Complete nombres, cargo, fecha de ingreso y sueldo mensual mayor que cero.";
            return;
        }

        await RunAsync(async () =>
        {
            await _api.CreateEmployeeAsync(new SavePayrollEmployee(
                identification,
                fullName,
                position,
                DateOnly.FromDateTime(EmployeeHireDate.Value.DateTime),
                null,
                EmployeeMonthlySalary));
            SuccessMessage = $"Empleado {fullName} registrado.";
            EmployeeIdentification = string.Empty;
            EmployeeFullName = string.Empty;
            EmployeePosition = string.Empty;
            EmployeeHireDate = DateTimeOffset.Now;
            EmployeeMonthlySalary = 0m;
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private Task LoadAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }
        var year = Period.Year;
        var month = Period.Month;
        return RunAsync(async () =>
        {
            var employees = CanReadEmployees ? _api.EmployeesAsync() : Task.FromResult<IReadOnlyList<PayrollEmployee>>([]);
            var novelties = CanReadNovelties ? _api.NoveltiesAsync(year, month) : Task.FromResult<IReadOnlyList<PayrollNovelty>>([]);
            var concepts = CanReadConcepts ? _api.ConceptsAsync() : Task.FromResult<IReadOnlyList<PayrollConcept>>([]);
            var runs = CanReadRuns ? _api.RunsAsync(year, month) : Task.FromResult<IReadOnlyList<PayrollRun>>([]);
            var obligations = CanReadObligations ? _api.ObligationsAsync(year, month) : Task.FromResult<IReadOnlyList<PayrollObligation>>([]);
            await Task.WhenAll(employees, novelties, concepts, runs, obligations);
            if (_session.TenantId is null || Period.Year != year || Period.Month != month)
            {
                return;
            }
            Replace(Employees, await employees); Replace(Novelties, await novelties);
            Replace(Concepts, (await concepts).Where(c => c.IsActive));
            Replace(Runs, await runs); Replace(Obligations, await obligations);
            SelectedRun ??= Runs.LastOrDefault();
            OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(IsEmployeeListEmpty));
            OnPropertyChanged(nameof(IsNoveltyListEmpty)); OnPropertyChanged(nameof(IsObligationListEmpty));
        });
    }

    [RelayCommand]
    private async Task GenerateAsync()
    {
        if (!ConfirmGenerate || IsBusy || !CanGenerate)
        {
            return;
        }
        ConfirmGenerate = false;
        await RunAsync(async () =>
        {
            var date = new DateOnly(Period.Year, Period.Month, DateTime.DaysInMonth(Period.Year, Period.Month));
            SelectedRun = await _api.GenerateAsync(new(Period.Year, Period.Month, date));
            SuccessMessage = "Rol preliminar calculado. Revise sus líneas antes de contabilizar.";
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private async Task PostAsync()
    {
        if (!ConfirmPost || SelectedRun is null || IsBusy || !CanPost)
        {
            return;
        }
        ConfirmPost = false;
        await RunAsync(async () =>
        {
            SelectedRun = await _api.PostAsync(SelectedRun.Id);
            SuccessMessage = "Rol contabilizado.";
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private async Task CreateNoveltyAsync()
    {
        if (!ConfirmNovelty || !CanWriteNovelty || IsBusy || SelectedEmployee is null || SelectedConcept is null
            || NoveltyQuantity <= 0 || NoveltyAmount is < 0)
        {
            return;
        }
        ConfirmNovelty = false;
        await RunAsync(async () =>
        {
            await _api.CreateNoveltyAsync(new(SelectedEmployee.Id, SelectedConcept.Id, Period.Year, Period.Month,
                NoveltyQuantity, NoveltyAmount, SupportReference?.Trim() ?? string.Empty));
            SuccessMessage = "Novedad registrada en el período.";
            NoveltyQuantity = 1; NoveltyAmount = null; SupportReference = null;
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
        }
    }

    partial void OnPeriodChanged(DateTimeOffset value)
    {
        SelectedRun = null;
        Runs.Clear(); Novelties.Clear(); Obligations.Clear();
        if (value.Month != 0)
        {
            _ = LoadCommand.ExecuteAsync(null);
        }
    }
    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> values)
    { target.Clear(); foreach (var value in values) target.Add(value); }
}
