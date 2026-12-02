using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ERP.Frontend.Shared.Mvvm;
using ERP.Frontend.Shared.Session;

namespace ERP.Frontend.Modules.Accounting.ViewModels;

/// <summary>
/// «Períodos contables» (ACC-04, #36): calendario mensual de la empresa activa,
/// con cierre, reapertura e historial.
/// </summary>
/// <remarks>
/// <para>
/// Cerrar un período impide registrar asientos nuevos con fecha dentro de ese rango (<c>period_closed</c>,
/// 422), sin alterar asientos existentes ni interrumpir reintentos idempotentes.
/// </para>
/// <para>
/// Consultar requiere <c>accounting.entries.read</c> (el mismo permiso del libro diario) y
/// administrar <c>accounting.periods.close</c>. El servidor vuelve a comprobar permisos y empresa.
/// </para>
/// </remarks>
public sealed partial class PeriodsViewModel : ViewModelBase
{
    private const int PageSize = 20;
    private readonly PeriodsApi _api;

    public PeriodsViewModel(PeriodsApi api, SessionState session)
    {
        _api = api;
        CanAdminister = session.Can("accounting.periods.close");
        Year = DateTime.Today.Year;
        Month = DateTime.Today.Month;
        _ = LoadCommand.ExecuteAsync(null);
    }

    public bool CanAdminister { get; }

    public ObservableCollection<AccountingPeriodItem> Periods { get; } = [];

    /// <summary>Historial del período seleccionado; vacío mientras no se abra ninguno.</summary>
    public ObservableCollection<AccountingPeriodEventItem> History { get; } = [];

    [ObservableProperty]
    public partial int Year { get; set; }

    [ObservableProperty]
    public partial int Month { get; set; }

    [ObservableProperty]
    public partial string? FormError { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HistoryTitle))]
    public partial AccountingPeriodItem? SelectedPeriod { get; set; }

    /// <summary>Período en espera de confirmación de cierre o reapertura.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransitionTitle))]
    [NotifyPropertyChangedFor(nameof(TransitionMessage))]
    [NotifyPropertyChangedFor(nameof(IsTransitioning))]
    [NotifyPropertyChangedFor(nameof(IsReasonRequired))]
    public partial AccountingPeriodItem? Pending { get; set; }

    [ObservableProperty]
    public partial string Reason { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ReasonError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int Page { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageLabel))]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(CanGoNext))]
    public partial int TotalPages { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial int TotalCount { get; set; }

    public bool IsTransitioning => Pending is not null;

    /// <summary>La reapertura exige motivo; el cierre lo admite pero no lo obliga.</summary>
    public bool IsReasonRequired => Pending is { IsOpen: false };

    public string TransitionTitle => Pending is { } period
        ? period.IsOpen ? $"Cerrar el período «{period.Name}»" : $"Reabrir el período «{period.Name}»"
        : string.Empty;

    public string TransitionMessage => Pending is { } period
        ? period.IsOpen
            ? $"Se cerrará «{period.Name}». No se podrán registrar asientos nuevos con fechas del {period.RangeLabel}. "
                + "Los asientos existentes no se modifican y los reintentos idempotentes se conservan."
            : "Indique el motivo de la reapertura; quedará en el historial junto con su usuario y la fecha."
        : string.Empty;

    public string HistoryTitle => SelectedPeriod is { } period
        ? $"Historial de «{period.Name}»"
        : "Historial";

    public string PageLabel => $"Página {Page} de {Math.Max(TotalPages, 1)} · {TotalCount} período(s)";

    public bool CanGoPrevious => !IsBusy && Page > 1;

    public bool CanGoNext => !IsBusy && Page < TotalPages;

    public bool IsEmpty => TotalCount == 0 && !IsBusy && ErrorMessage is null;

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _api.ListAsync(Page, PageSize);
            if (result.Items.Count == 0 && Page > 1)
            {
                Page = Math.Max(1, result.TotalPages);
                result = await _api.ListAsync(Page, PageSize);
            }

            Periods.Clear();
            foreach (var period in result.Items)
            {
                Periods.Add(period);
            }

            TotalCount = result.TotalCount;
            TotalPages = result.TotalPages;
        });

        Refresh();
    }

    [RelayCommand]
    private async Task CreateMonthAsync()
    {
        if (!CanAdminister || IsBusy)
        {
            return;
        }

        ClearMessages();
        if (!IsYearValid(Year) || Month is < 1 or > 12)
        {
            FormError = "Indique un año entre 2000 y 2100 y un mes entre 1 y 12.";
            return;
        }

        await RunAsync(async () =>
        {
            var created = await _api.CreateMonthAsync(Year, Month);
            SuccessMessage = $"Período «{created.Name}» creado ({created.RangeLabel}).";
        });

        if (ErrorMessage is null)
        {
            Page = 1;
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task GenerateYearAsync()
    {
        if (!CanAdminister || IsBusy)
        {
            return;
        }

        ClearMessages();
        if (!IsYearValid(Year))
        {
            FormError = "Indique un año entre 2000 y 2100.";
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _api.GenerateYearAsync(Year);
            SuccessMessage = result.Created == 0
                ? $"El año {result.Year} ya estaba completo: no se creó ningún período."
                : $"Año {result.Year}: {result.Created} período(s) creados y {result.Skipped} ya existentes, "
                    + "que se dejaron tal como estaban.";
        });

        if (ErrorMessage is null)
        {
            Page = 1;
            await LoadAsync();
        }
    }

    [RelayCommand]
    private void AskTransition(AccountingPeriodItem period)
    {
        if (CanAdminister && !IsBusy)
        {
            ClearMessages();
            Pending = period;
            Reason = string.Empty;
        }
    }

    [RelayCommand]
    private void CancelTransition()
    {
        if (!IsBusy)
        {
            Pending = null;
            Reason = string.Empty;
            ReasonError = null;
        }
    }

    [RelayCommand]
    private async Task ConfirmTransitionAsync()
    {
        if (!CanAdminister || IsBusy || Pending is not { } period)
        {
            return;
        }

        ClearMessages();
        var reason = Reason.Trim();
        if (!period.IsOpen && reason.Length == 0)
        {
            // Se comprueba aquí para no gastar una llamada que el servidor rechazaría igualmente.
            ReasonError = "Indique el motivo de la reapertura del período.";
            return;
        }

        await RunAsync(async () =>
        {
            var saved = period.IsOpen
                ? await _api.CloseAsync(period.Id, reason.Length == 0 ? null : reason)
                : await _api.ReopenAsync(period.Id, reason);
            Pending = null;
            Reason = string.Empty;
            SuccessMessage = saved.IsOpen
                ? $"Período «{saved.Name}» reabierto."
                : $"Período «{saved.Name}» cerrado. No se admitirán asientos nuevos en esas fechas.";
        });

        if (ErrorMessage is null)
        {
            await LoadAsync();
            if (SelectedPeriod?.Id == period.Id)
            {
                await ShowHistoryAsync(period);
            }
        }
    }

    [RelayCommand]
    private async Task ShowHistoryAsync(AccountingPeriodItem period)
    {
        if (IsBusy)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var events = await _api.HistoryAsync(period.Id);
            SelectedPeriod = Periods.FirstOrDefault(p => p.Id == period.Id) ?? period;
            History.Clear();
            foreach (var item in events)
            {
                History.Add(item);
            }
        });
    }

    [RelayCommand]
    private void CloseHistory()
    {
        SelectedPeriod = null;
        History.Clear();
    }

    [RelayCommand]
    private Task PreviousPageAsync()
    {
        if (Page <= 1)
        {
            return Task.CompletedTask;
        }

        Page--;
        return LoadAsync();
    }

    [RelayCommand]
    private Task NextPageAsync()
    {
        if (Page >= TotalPages)
        {
            return Task.CompletedTask;
        }

        Page++;
        return LoadAsync();
    }

    private static bool IsYearValid(int year) => year is >= 2000 and <= 2100;

    private void ClearMessages()
    {
        ErrorMessage = null;
        SuccessMessage = null;
        FormError = null;
        ReasonError = null;
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(PageLabel));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
    }
}
