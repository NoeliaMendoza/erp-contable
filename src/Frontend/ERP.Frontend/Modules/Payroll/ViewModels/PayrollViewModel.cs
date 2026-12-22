using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Modules.Inventory.ViewModels;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Payroll.ViewModels;

public sealed partial class PayrollViewModel : ViewModelBase
{
    private const int PageSize = 10;
    private readonly PayrollApi _api;
    private readonly SessionState _session;

    public PayrollViewModel(PayrollApi api, SessionState session, InventoryLiveRefresh? live = null)
    {
        _api = api;
        _session = session;
        Live = live ?? new();
        CanReadEmployees = session.Can("payroll.employees.read");
        CanWriteEmployees = session.Can("payroll.employees.write");
        CanReadRuns = session.Can("payroll.runs.read");
        CanReadNovelties = session.Can("payroll.novelties.read");
        CanReadConcepts = session.Can("payroll.concepts.read");
        CanWriteNovelty = session.Can("payroll.novelties.write");
        CanReadObligations = session.Can("payroll.obligations.read");
        CanGenerate = session.Can("payroll.runs.generate");
        CanPost = session.Can("payroll.runs.post");
        EmployeesPage = new(Employees, PageSize);
        NoveltiesPage = new(Novelties, PageSize);
        ObligationsPage = new(Obligations, PageSize);
        Period = DateTimeOffset.Now;
        _ = LoadCommand.ExecuteAsync(null);
    }

    /// <summary>Recarga la pantalla cuando el servidor avisa que cambiaron datos de la empresa (también desde otra ventana).</summary>
    public InventoryLiveRefresh Live { get; }

    internal Task RefreshLiveAsync(CancellationToken ct) => ct.IsCancellationRequested ? Task.CompletedTask : LoadCommand.ExecuteAsync(null);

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
    public ClientPager<PayrollEmployee> EmployeesPage { get; }
    public ClientPager<PayrollNovelty> NoveltiesPage { get; }
    public ClientPager<PayrollObligation> ObligationsPage { get; }

    /// <summary>Solo los empleados activos reciben novedades.</summary>
    public IEnumerable<PayrollEmployee> ActiveEmployees => Employees.Where(e => e.Status == "Active");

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

    // Errores junto a cada campo del formulario de novedades.
    [ObservableProperty] public partial string? EmployeeError { get; set; }
    [ObservableProperty] public partial string? ConceptError { get; set; }
    [ObservableProperty] public partial string? QuantityError { get; set; }
    [ObservableProperty] public partial string? AmountError { get; set; }
    [ObservableProperty] public partial string? SupportError { get; set; }

    public string PeriodLabel => $"{Period:MM/yyyy}";
    public bool IsEmpty => Employees.Count + Novelties.Count + Runs.Count + Obligations.Count == 0 && !IsBusy;
    public bool IsEmployeeListEmpty => Employees.Count == 0;
    public bool IsNoveltyListEmpty => Novelties.Count == 0;
    public bool IsObligationListEmpty => Obligations.Count == 0;
    public bool IsRunListEmpty => Runs.Count == 0;
    public bool HasSelectedRun => SelectedRun is not null;
    public bool CanPostSelected => CanPost && SelectedRun?.Status == "Draft";

    partial void OnSelectedRunChanged(PayrollRun? value)
    {
        OnPropertyChanged(nameof(CanPostSelected));
        OnPropertyChanged(nameof(HasSelectedRun));
        ConfirmPost = false;
    }

    partial void OnSelectedEmployeeChanged(PayrollEmployee? value) => EmployeeError = null;
    partial void OnSelectedConceptChanged(PayrollConcept? value) => ConceptError = null;
    partial void OnNoveltyQuantityChanged(decimal value) => QuantityError = null;
    partial void OnNoveltyAmountChanged(decimal? value) => AmountError = null;
    partial void OnSupportReferenceChanged(string? value) => SupportError = null;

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
            var selectedId = SelectedRun?.Id;
            var selectedEmployeeId = SelectedEmployee?.Id;
            var selectedConceptId = SelectedConcept?.Id;
            Replace(Employees, await employees); Replace(Novelties, await novelties);
            Replace(Concepts, (await concepts).Where(c => c.IsActive));
            Replace(Runs, await runs); Replace(Obligations, await obligations);
            // Conserva la selección al recargar (por ejemplo, cuando otra ventana registró un cambio).
            SelectedRun = Runs.FirstOrDefault(r => r.Id == selectedId) ?? Runs.LastOrDefault();
            SelectedEmployee = Employees.FirstOrDefault(e => e.Id == selectedEmployeeId);
            SelectedConcept = Concepts.FirstOrDefault(c => c.Id == selectedConceptId);
            OnPropertyChanged(nameof(ActiveEmployees));
            NotifyLists();
        });
    }

    /// <summary>Revisa el formulario y, si está completo, pide la confirmación antes de registrar.</summary>
    [RelayCommand]
    private void PrepareNovelty()
    {
        SuccessMessage = null;
        ConfirmNovelty = ValidateNovelty();
    }

    [RelayCommand] private void CancelNovelty() => ConfirmNovelty = false;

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
            SuccessMessage = "Rol contabilizado. El asiento quedó registrado en el libro diario.";
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private async Task CreateNoveltyAsync()
    {
        if (!ConfirmNovelty || !CanWriteNovelty || IsBusy)
        {
            return;
        }
        if (!ValidateNovelty())
        {
            ConfirmNovelty = false;
            return;
        }
        ConfirmNovelty = false;
        var employee = SelectedEmployee!;
        var concept = SelectedConcept!;
        await RunAsync(async () =>
        {
            await _api.CreateNoveltyAsync(new(employee.Id, concept.Id, Period.Year, Period.Month,
                NoveltyQuantity, NoveltyAmount, SupportReference!.Trim()));
            SuccessMessage = "Novedad registrada en el período.";
            NoveltyQuantity = 1; NoveltyAmount = null; SupportReference = null;
            SelectedEmployee = null; SelectedConcept = null;
            ClearNoveltyErrors();
        });
        if (ErrorMessage is null)
        {
            await LoadCommand.ExecuteAsync(null);
        }
    }

    /// <summary>Valida cada campo y deja el mensaje junto al que falla, con la forma de corregirlo.</summary>
    internal bool ValidateNovelty()
    {
        EmployeeError = SelectedEmployee is null ? "Seleccione el empleado." : null;
        ConceptError = SelectedConcept is null ? "Seleccione el concepto, por ejemplo horas extra o anticipo." : null;
        QuantityError = NoveltyQuantity <= 0 ? "La cantidad debe ser mayor que 0, por ejemplo 6 horas." : null;
        AmountError = NoveltyAmount is <= 0
            ? "El importe debe ser mayor que 0. Déjelo vacío para que se calcule con el parámetro vigente."
            : null;
        SupportError = string.IsNullOrWhiteSpace(SupportReference)
            ? "Indique el documento de respaldo, por ejemplo «Hoja de horas de diciembre»."
            : null;
        return EmployeeError is null && ConceptError is null && QuantityError is null
            && AmountError is null && SupportError is null;
    }

    private void ClearNoveltyErrors()
    {
        EmployeeError = null; ConceptError = null; QuantityError = null; AmountError = null; SupportError = null;
    }

    partial void OnPeriodChanged(DateTimeOffset value)
    {
        SelectedRun = null;
        ConfirmGenerate = false;
        Runs.Clear(); Novelties.Clear(); Obligations.Clear();
        OnPropertyChanged(nameof(PeriodLabel));
        NotifyLists();
        if (value.Month != 0)
        {
            _ = LoadCommand.ExecuteAsync(null);
        }
    }

    private void NotifyLists()
    {
        OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(IsEmployeeListEmpty));
        OnPropertyChanged(nameof(IsNoveltyListEmpty)); OnPropertyChanged(nameof(IsObligationListEmpty));
        OnPropertyChanged(nameof(IsRunListEmpty));
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> values)
    { target.Clear(); foreach (var value in values) target.Add(value); }
}
